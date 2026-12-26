#nullable enable
using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using Mahjong.LocalHost;
using Mahjong.Domain.Stacking;
using Mahjong.Domain;
using Mahjong.Unity.UI;
using Mahjong.Unity.UI.Session;
using Mahjong.Unity.Table;
using Mahjong.Client;
using UnityEngine;
using UnityEngine.SceneManagement;

namespace Mahjong.Unity.App
{
    /// <summary>
    /// Distinguishes a rejected scene transition from a scene that actually failed
    /// to load. Callers must never tear down another owner on Busy.
    /// </summary>
    public enum SceneLoadOutcome
    {
        Loaded = 0,
        Busy = 1,
        Failed = 2
    }

    public sealed class AppRouter : IAppNavigation, ILocalLiteNavigation,
        ILocalLiteOpeningShuffleNavigation, ILocalLitePreparationNavigation, ILocalLiteMatchNavigation,
        ILocalLiteRoundSettlementSource, ILocalLiteDisplayedScoreBridge, ILocalLiteSettlementReconciliation,
        ILocalLiteContinuationReconciliation
    {
        private readonly AppComposition _composition;
        private readonly BackRouter _backRouter;
        private SceneId _currentScene = SceneId.Boot;
        private bool _isTransitioning;
        private int _startInFlight;
        private long _navigationGeneration;
        private string _lastCharacterId = "player";
        private PreparedOpening? _openingPreparation;
        private bool _currentRoundRecorded;
        private bool _settlementOpening;
        private string? _lastAutoOpenedSettlementRoundId;
        private string? _pendingSettlementRoundId;
        private string? _uncertainSettlementRoundId;
        private bool _settlementRecordUncertain;
        private string? _pendingSettlementMatchId;
        private ulong _settlementObservedVersion, _settlementRejectedVersion;
        private bool _settlementRejected;
        private double _settlementLoadRetryAt;
        private SessionCoordinator? _settlementSession;
#if UNITY_EDITOR
        // Editor-only boundary wrappers let integration tests inject transport and
        // scene failures while the real LocalHost remains the record authority.
        private Func<Func<Task<LocalMatchSnapshot>>, Task<LocalMatchSnapshot>>? _settlementRecordTestBoundary;
        private Func<Func<Task<bool>>, Task<bool>>? _settlementLoadTestBoundary;
#endif
        private LocalLiteRoundSettlementSummary? _lastRoundSettlementSummary;
        private string? _displayedScoreSession, _displayedScoreRoom, _displayedScoreRound, _displayedScoreScope;
        private long _displayedScoreGeneration;
        private ulong _displayedScoreOwnerEpoch, _displayedScoreBindingEpoch, _displayedScoreConnectionEpoch;
        private long[]? _displayedScores;
        private bool _displayedScoreAnimate;

        public void CaptureDisplayedScores(string sessionId, string roomId, string roundId, string scopeId, long generation,
            ulong ownerEpoch, ulong bindingEpoch, ulong connectionEpoch,
            IReadOnlyList<long> scores, bool animate)
        {
            if (!_composition.Config.localLiteMode || _currentScene != SceneId.Table || scores.Count != 4 ||
                string.IsNullOrEmpty(sessionId) || string.IsNullOrEmpty(roomId) || string.IsNullOrEmpty(roundId) ||
                _composition.CurrentProductMatch?.RoundId != roundId) return;
            _displayedScoreSession = sessionId; _displayedScoreRoom = roomId; _displayedScoreRound = roundId; _displayedScoreScope = scopeId;
            _displayedScoreGeneration = generation;
            _displayedScoreOwnerEpoch = ownerEpoch; _displayedScoreBindingEpoch = bindingEpoch;
            _displayedScoreConnectionEpoch = connectionEpoch;
            _displayedScores = new[] { scores[0], scores[1], scores[2], scores[3] };
            _displayedScoreAnimate = animate;
        }

        public bool TryTakeDisplayedScores(string sessionId, string roomId, string roundId, string scopeId, long generation,
            ulong ownerEpoch, ulong bindingEpoch, ulong connectionEpoch,
            out IReadOnlyList<long> scores, out bool animate)
        {
            scores = Array.Empty<long>(); animate = false;
            if (_displayedScores == null) return false;
            if (_displayedScoreSession != sessionId || _displayedScoreRoom != roomId || _displayedScoreRound != roundId ||
                _displayedScoreScope != scopeId || _displayedScoreGeneration != generation ||
                _displayedScoreOwnerEpoch != ownerEpoch || _displayedScoreBindingEpoch != bindingEpoch ||
                _displayedScoreConnectionEpoch != connectionEpoch)
            {
                _displayedScores = null;
                return false;
            }
            scores = _displayedScores; animate = _displayedScoreAnimate;
            _displayedScores = null;
            return true;
        }
        private SessionCoordinator? _openingSession;
        private string? _openingMatchId, _openingRoundId;
        private ulong _openingVersion, _openingSequence;
        public int FreshOpeningOriginsObserved { get; private set; }
        public int OpeningGrantsDelivered { get; private set; }

        public V3OpeningGrant? TakeOpeningGrant(SessionCoordinator? session)
        {
            SessionCoordinator? expected = _openingSession;
            string? match = _openingMatchId, round = _openingRoundId;
            _openingSession = null; _openingMatchId = null; _openingRoundId = null;
            var current = session?.Current;
            var binding = current?.Binding;
            var control = current?.PlayerSnapshot?.PrivateView?.Control;
            if (session == null || !ReferenceEquals(session, expected) || !session.IsInitialOpeningConnection || binding == null ||
                control == null || control.ControlledByComputer ||
                string.IsNullOrEmpty(match) || string.IsNullOrEmpty(round) ||
                !ReferenceEquals(_composition.SessionCoordinator, session) || _composition.CurrentProductMatch?.MatchId != match ||
                _composition.CurrentProductMatch?.RoundId != round) return null;
            OpeningGrantsDelivered++;
            return new V3OpeningGrant(match!, round!, session.Generation, binding, control.ControlEpoch, _openingVersion, _openingSequence,
                () => session.IsInitialOpeningConnection && ReferenceEquals(_composition.SessionCoordinator, session));
        }

        public event Action<SceneId>? SceneLoaded;

        public SceneId CurrentScene => _currentScene;
        public bool IsTransitioning => _isTransitioning;

        /// <summary>True while one owner is inside StartLocalGameAsync.</summary>
        public bool IsStartInFlight => Volatile.Read(ref _startInFlight) != 0;

        public AppRouter(AppComposition composition, BackRouter backRouter)
        {
            _composition = composition ?? throw new ArgumentNullException(nameof(composition));
            _backRouter = backRouter ?? throw new ArgumentNullException(nameof(backRouter));

            _backRouter.SetTransitionGate(() => _isTransitioning);
            UpdateBackRouterForScene(_currentScene);
        }

        public void OpenLobby()
        {
            _ = LoadAsync(SceneId.Lobby);
        }

        public void OpenTable()
        {
            _ = LoadAsync(SceneId.Table);
        }

        public void OpenSpectator()
        {
            _ = LoadAsync(SceneId.Spectator);
        }

        public void OpenSettlement()
        {
            _ = OpenSettlementAsync(_pendingSettlementRoundId);
        }

        public bool TryOpenLocalMatchSettlement(string roundId)
        {
            if (_currentScene != SceneId.Table || _settlementOpening || _isTransitioning || IsStartInFlight ||
                string.IsNullOrEmpty(roundId) ||
                string.Equals(_lastAutoOpenedSettlementRoundId, roundId, StringComparison.Ordinal) ||
                _composition.CurrentProductMatch is not { } match ||
                !string.Equals(match.RoundId, roundId, StringComparison.Ordinal)) return false;
            _pendingSettlementRoundId = roundId;
            _pendingSettlementMatchId = match.MatchId;
            _settlementSession = _composition.SessionCoordinator;
            _settlementLoadRetryAt = 0;
            _ = OpenSettlementAsync(roundId);
            return true;
        }

        public void ReconcilePendingSettlement(string roundId, ulong stateVersion)
        {
            if (_currentScene != SceneId.Table) return;
            if (_pendingSettlementRoundId == null || _pendingSettlementRoundId == roundId)
                _settlementObservedVersion = Math.Max(_settlementObservedVersion, stateVersion);
            if (_settlementOpening || _isTransitioning || _pendingSettlementRoundId != roundId) return;
            var match = _composition.CurrentProductMatch;
            if (match == null || match.MatchId != _pendingSettlementMatchId ||
                !ReferenceEquals(_settlementSession, _composition.SessionCoordinator)) return;
            if (_settlementLoadRetryAt > 0 && Time.realtimeSinceStartupAsDouble >= _settlementLoadRetryAt &&
                _currentRoundRecorded && HasRoundRecord(match, roundId))
            {
                _settlementLoadRetryAt = 0;
                _ = OpenSettlementAsync(roundId);
                return;
            }
            if (_settlementRejected && _settlementObservedVersion > _settlementRejectedVersion && match.RoundId == roundId)
            {
                _settlementRejected = false;
                _ = OpenSettlementAsync(roundId);
                return;
            }
            if (!_settlementRecordUncertain || !HasRoundRecord(match, roundId)) return;
            _settlementRecordUncertain = false;
            _uncertainSettlementRoundId = null;
            _currentRoundRecorded = true;
            _ = OpenSettlementAsync(roundId);
        }

        private static bool HasRoundRecord(LocalMatchSnapshot? match, string? roundId)
        {
            if (match == null || string.IsNullOrEmpty(roundId)) return false;
            foreach (LocalMatchRoundRecord record in match.Records)
                if (string.Equals(record.RoundId, roundId, StringComparison.Ordinal)) return true;
            return false;
        }

        private async Task OpenSettlementAsync(string? expectedRoundId)
        {
            if (_settlementOpening) return;
            _settlementOpening = true;
            long generation = Volatile.Read(ref _navigationGeneration);
            var session = _composition.SessionCoordinator;
            string? matchId = _composition.CurrentProductMatch?.MatchId;
            ulong attemptedVersion = _settlementObservedVersion;
            try
            {
                if (_composition.CurrentProductMatch != null && !_currentRoundRecorded)
                {
                    var before = _composition.CurrentProductMatch;
                    if (HasRoundRecord(before, expectedRoundId)) _currentRoundRecorded = true;
                    else
                    {
                        if (_settlementRecordUncertain &&
                            string.Equals(_uncertainSettlementRoundId, expectedRoundId, StringComparison.Ordinal)) return;
                        try
                        {
#if UNITY_EDITOR
                            if (_settlementRecordTestBoundary != null)
                                await _settlementRecordTestBoundary(() => _composition.CompleteProductRoundAsync(CancellationToken.None));
                            else
#endif
                                await _composition.CompleteProductRoundAsync(CancellationToken.None);
                        }
                        catch (InvalidOperationException ex) when (ex.Data[LocalRoundRecordFailure.NotTerminalMarker] is true)
                        {
                            if (generation != Volatile.Read(ref _navigationGeneration) ||
                                !ReferenceEquals(session, _composition.SessionCoordinator) ||
                                _composition.CurrentProductMatch?.MatchId != matchId) return;
                            _uncertainSettlementRoundId = null;
                            _settlementRecordUncertain = false;
                            _settlementRejected = true;
                            // A newer projection can arrive while the rejected
                            // recording call is in flight; do not lose that update.
                            _settlementRejectedVersion = attemptedVersion;
                            LocalLiteRunContext.SetPublicError("LOCAL_MATCH_ROUND_NOT_TERMINAL");
                            return;
                        }
                        catch
                        {
                            if (generation != Volatile.Read(ref _navigationGeneration) ||
                                !ReferenceEquals(session, _composition.SessionCoordinator) ||
                                _composition.CurrentProductMatch?.MatchId != matchId) return;
                            // Reconcile against the match record before deciding whether
                            // the result was committed. Never replay an unknown outcome.
                            var afterFailure = _composition.CurrentProductMatch;
                            if (afterFailure?.MatchId != matchId || !HasRoundRecord(afterFailure, expectedRoundId))
                            {
                                _uncertainSettlementRoundId = expectedRoundId;
                                _settlementRecordUncertain = true;
                                throw;
                            }
                        }
                        if (generation != Volatile.Read(ref _navigationGeneration) ||
                            !ReferenceEquals(session, _composition.SessionCoordinator) ||
                            _composition.CurrentProductMatch?.MatchId != matchId) return;
                        _currentRoundRecorded = true;
                    }
                }
                _lastRoundSettlementSummary = _composition.CurrentTerminalRoundSummary ?? _lastRoundSettlementSummary;
                Task<bool> load;
#if UNITY_EDITOR
                if (_settlementLoadTestBoundary != null)
                    load = _settlementLoadTestBoundary(() => LoadAsync(SceneId.Settlement));
                else
#endif
                    load = LoadAsync(SceneId.Settlement);
                long loadGeneration = Volatile.Read(ref _navigationGeneration);
                bool loaded = await load;
                if (loadGeneration != Volatile.Read(ref _navigationGeneration) ||
                    !ReferenceEquals(session, _composition.SessionCoordinator) ||
                    _composition.CurrentProductMatch?.MatchId != matchId) return;
                if (loaded)
                {
                    _lastAutoOpenedSettlementRoundId = expectedRoundId;
                    _pendingSettlementRoundId = null;
                    _pendingSettlementMatchId = null;
                    _uncertainSettlementRoundId = null;
                    _settlementRecordUncertain = false;
                    _settlementRejected = false;
                    _settlementLoadRetryAt = 0;
                    _settlementSession = null;
                }
                else if (_currentScene == SceneId.Table && _pendingSettlementRoundId == expectedRoundId &&
                         HasRoundRecord(_composition.CurrentProductMatch, expectedRoundId))
                    _settlementLoadRetryAt = Time.realtimeSinceStartupAsDouble + 1;
            }
            catch (Exception ex)
            {
                Debug.LogWarning("LOCAL_MATCH_ROUND_RECORD_FAILED: " + ex.GetType().Name);
                LocalLiteRunContext.SetPublicError("LOCAL_MATCH_ROUND_RECORD_FAILED");
            }
            finally { _settlementOpening = false; }
        }

        public LocalLiteRoundSettlementSummary? LastRoundSettlement =>
            _composition.Config.localLiteMode
                ? _composition.CurrentTerminalRoundSummary ?? _lastRoundSettlementSummary
                : null;

        public LocalLiteMatchProgress? CurrentMatchProgress
        {
            get
            {
                LocalMatchSnapshot? match = _composition.CurrentProductMatch;
                return match == null ? null : new LocalLiteMatchProgress(
                    match.RoundWind, match.RoundNumber, match.Honba,
                    match.Finished ? match.FinalScores : match.Scores,
                    match.Finished, match.RankingSeats,
                    LastRoundSettlement, match.FinishReason);
            }
        }

        public void BackToMenu()
        {
            _ = ReturnToMenuAsync();
        }

        public bool IsLocalGameStartAvailable => _composition.SupportsLocalStart;

        public Task<LocalGameStartResult> StartLocalGameAsync() => StartLocalGameAsync(null);

        public Task<LocalGameStartResult> RestartLocalGameAsync() => RestartLocalGameAsync(null);

        public Task<LocalGameStartResult> RestartLocalGameAsync(ShuffleTarget? target) =>
            RestartLocalGameCoreAsync(target, null);

        public ILocalLiteOpeningPreparation BeginOpeningPreparation()
        {
            if (!_composition.Config.localLiteMode || _startInFlight != 0 || _isTransitioning)
                throw new InvalidOperationException("Local opening preparation is unavailable.");
            _openingPreparation = new PreparedOpening(LocalOpeningPreparation.Begin(aiCheats: true));
            return _openingPreparation;
        }

        public Task<LocalGameStartResult> StartPreparedLocalGameAsync(
            string? scenarioId, string characterId, ILocalLiteOpeningPreparation preparation)
        {
            IReadOnlyList<ShuffleSelection?>? selections = TakePreparedSelections(preparation);
            return selections == null
                ? Task.FromResult(LocalGameStartResult.Failed(LocalGameStartResult.UnexpectedFailureCode))
                : StartLocalGameCoreAsync(scenarioId, characterId, null, selections);
        }

        public Task<LocalGameStartResult> RestartPreparedLocalGameAsync(ILocalLiteOpeningPreparation preparation)
        {
            IReadOnlyList<ShuffleSelection?>? selections = TakePreparedSelections(preparation);
            return selections == null
                ? Task.FromResult(LocalGameStartResult.Failed(LocalGameStartResult.UnexpectedFailureCode))
                : RestartLocalGameCoreAsync(null, selections);
        }

        public async Task<LocalGameStartResult> StartPreparedLocalMatchAsync(
            MatchLength length, string characterId, ILocalLiteOpeningPreparation preparation,
            Mahjong.Domain.Cheat.SeatCharacters? characters = null)
        {
            if (characters != null && characters.ForSeat(0) != characterId)
                return LocalGameStartResult.Rejected(LocalGameStartResult.UnexpectedFailureCode);
            IReadOnlyList<ShuffleSelection?>? selections = TakePreparedSelections(preparation);
            if (selections == null)
                return LocalGameStartResult.Failed(LocalGameStartResult.UnexpectedFailureCode);
            try
            {
                await _composition.BeginProductMatchAsync(length, CancellationToken.None, characters);
                LocalGameStartResult result = await StartLocalGameCoreAsync(null, characterId, null, selections, true);
                if (result.Status != LocalGameStartStatus.Started && _composition.SessionCoordinator == null)
                    await _composition.EndProductMatchAsync(CancellationToken.None);
                return result;
            }
            catch (Exception ex)
            {
                Debug.LogWarning("LOCAL_MATCH_START_FAILED: " + ex.GetType().Name);
                if (_composition.SessionCoordinator == null)
                {
                    try { await _composition.EndProductMatchAsync(CancellationToken.None); }
                    catch (Exception cleanup) { Debug.LogWarning("LOCAL_MATCH_CLEANUP_FAILED: " + cleanup.GetType().Name); }
                }
                return LocalGameStartResult.Failed(LocalGameStartResult.UnexpectedFailureCode);
            }
        }

        public async Task<LocalGameStartResult> ContinuePreparedLocalMatchAsync(
            ILocalLiteOpeningPreparation preparation)
        {
            IReadOnlyList<ShuffleSelection?>? selections = TakePreparedSelections(preparation);
            LocalMatchSnapshot? match = _composition.CurrentProductMatch;
            if (selections == null || match == null || match.Finished || !_currentRoundRecorded)
                return LocalGameStartResult.Rejected(LocalGameStartResult.UnexpectedFailureCode);
            if (_startInFlight != 0 || _isTransitioning) return LocalGameStartResult.RejectedBusy();
            ShutdownResult closed = await _composition.ShutdownAsync("NEXT_MATCH_ROUND");
            if (!closed.MenuAllowed) return TerminalStartResult();
            LocalGameStartResult result = await StartLocalGameCoreAsync(
                null, _lastCharacterId, null, selections, true);
            if (result.Status == LocalGameStartStatus.Started) _currentRoundRecorded = false;
            return result;
        }

        public LocalLiteContinuationEvidence CheckContinuation(string settledRoundId, string sessionId, string roomId, string scopeId, string accountId,
            ulong ownerEpoch, ulong bindingEpoch, ulong connectionEpoch)
        {
            if (_composition.IsTerminal) return LocalLiteContinuationEvidence.Terminal;
            if (IsStartInFlight || _isTransitioning || _composition.IsShutdownInProgress) return LocalLiteContinuationEvidence.Unknown;
            LocalMatchSnapshot? match = _composition.CurrentProductMatch;
            SessionViewState? current = _composition.SessionCoordinator?.Current;
            if (match == null || !HasRoundRecord(match, settledRoundId) || current?.Binding == null ||
                current.State != TableConnectionState.Ready || current.Binding.SessionId != sessionId ||
                current.Binding.RoomId != roomId || current.Binding.ScopeId != scopeId || current.Binding.AccountId != accountId ||
                current.Binding.OwnerEpoch != ownerEpoch || current.Binding.BindingEpoch != bindingEpoch ||
                current.Binding.ConnectionEpoch != connectionEpoch) return LocalLiteContinuationEvidence.Unknown;
            if (_currentScene == SceneId.Table && current.PlayerSnapshot?.RoundId == match.RoundId && match.RoundId != settledRoundId)
                return LocalLiteContinuationEvidence.Started;
            if (_currentScene == SceneId.Settlement && current.PlayerSnapshot?.RoundId == settledRoundId &&
                current.Binding.Role == 1 && current.PlayerSnapshot.PrivateView?.Seat == current.Binding.SeatId &&
                current.PlayerSnapshot.PrivateView?.Control is { ControlledByComputer: false } &&
                current.Binding.SessionId == sessionId && current.Binding.RoomId == roomId && current.Binding.ScopeId == scopeId)
                return LocalLiteContinuationEvidence.NotStarted;
            return LocalLiteContinuationEvidence.Unknown;
        }

        private IReadOnlyList<ShuffleSelection?>? TakePreparedSelections(ILocalLiteOpeningPreparation preparation)
        {
            if (_openingPreparation == null || !ReferenceEquals(_openingPreparation, preparation) ||
                !_openingPreparation.CanFinalize) return null;
            IReadOnlyList<ShuffleSelection?> selections = _openingPreparation.Freeze();
            _openingPreparation = null;
            return selections;
        }

        private async Task<LocalGameStartResult> RestartLocalGameCoreAsync(
            ShuffleTarget? target, IReadOnlyList<ShuffleSelection?>? selections)
        {
            if (!_composition.Config.localLiteMode)
                return LocalGameStartResult.Failed(LocalGameStartResult.UnexpectedFailureCode);
            if (target.HasValue && !ShuffleTargetRules.IsDefined(target.Value))
                return LocalGameStartResult.Failed(LocalGameStartResult.UnexpectedFailureCode);
            if (_startInFlight != 0 || _isTransitioning) return LocalGameStartResult.Busy();
            bool returned = await ReturnToMenuAsync();
            if (!returned)
                return _composition.IsTerminal
                    ? TerminalStartResult()
                    : LocalGameStartResult.Busy();
            LocalGameStartResult restarted = await StartLocalGameCoreAsync(null, _lastCharacterId, target, selections);
            if (restarted.Status != LocalGameStartStatus.Started)
            {
                string error = restarted.StableErrorCode ?? restarted.Status.ToString();
                LocalLiteRunContext.SetPublicError(error);
                UnityEngine.Object.FindObjectOfType<MenuPresenter>()?.ShowLiteError(error);
            }
            return restarted;
        }

        public Task<bool> ReturnToMenuLiteAsync() => ReturnToMenuAsync();

        public Task<LocalGameStartResult> StartLocalGameAsync(string? scenarioId) =>
            StartLocalGameAsync(scenarioId, "player");

        public Task<LocalGameStartResult> StartLocalGameAsync(string? scenarioId, string characterId) =>
            StartLocalGameAsync(scenarioId, characterId, null);

        public Task<LocalGameStartResult> StartLocalGameAsync(string? scenarioId, string characterId, ShuffleTarget? target) =>
            StartLocalGameCoreAsync(scenarioId, characterId, target, null);

        private async Task<LocalGameStartResult> StartLocalGameCoreAsync(
            string? scenarioId, string characterId, ShuffleTarget? target,
            IReadOnlyList<ShuffleSelection?>? selections, bool freshMatchRequest = false)
        {
            if (!Mahjong.Domain.Cheat.PlayerCharacterIds.IsSupported(characterId))
                return LocalGameStartResult.Failed(LocalGameStartResult.UnexpectedFailureCode);
            if (target.HasValue && (!ShuffleTargetRules.IsDefined(target.Value) || scenarioId != null))
                return LocalGameStartResult.Failed(LocalGameStartResult.UnexpectedFailureCode);
            if (selections != null && (scenarioId != null || target.HasValue || selections.Count != 4))
                return LocalGameStartResult.Failed(LocalGameStartResult.UnexpectedFailureCode);
            // One owner per router. The second concurrent call is rejected before it
            // can enter AppComposition, load a scene or run any shutdown/cleanup.
            if (Interlocked.CompareExchange(ref _startInFlight, 1, 0) != 0)
            {
                Debug.LogWarning("NAV_BUSY: StartLocalGameAsync rejected, another local start is in flight");
                return LocalGameStartResult.Busy();
            }

            if (_isTransitioning)
            {
                Volatile.Write(ref _startInFlight, 0);
                Debug.LogWarning("NAV_BUSY: StartLocalGameAsync rejected, transition already in progress");
                return LocalGameStartResult.Busy();
            }

            long generationAtStart = Interlocked.Read(ref _navigationGeneration);
            SceneId sceneAtStart = _currentScene;
            bool keepOpeningGrant = false;
            try
            {
            if (_composition.Config.localLiteMode)
            {
                LocalLiteRunContext.SetPublicError(null);
                LocalLiteRunContext.SetCharacter(characterId);
                if (!LocalLiteRunContext.RecordStage(scenarioId, "starting"))
                {
                    LocalLiteRunContext.SetPublicError("LOCAL_LITE_DIAGNOSTICS_UNAVAILABLE");
                    return LocalGameStartResult.Failed("LOCAL_LITE_DIAGNOSTICS_UNAVAILABLE");
                }
            }
                if (!_composition.SupportsLocalStart)
                {
                    if (_composition.IsTerminal)
                    {
                        return TerminalStartResult();
                    }

                    if (_composition.IsShutdownInProgress)
                    {
                        // Do not issue a start against a closing owner; this is not a
                        // retryable host failure and must not create a session.
                        return LocalGameStartResult.Busy();
                    }

                    return LocalGameStartResult.Failed(LocalGameStartResult.LocalHostUnavailableCode);
                }

                try
                {
                    await _composition.PrepareLocalLiteGameAsync(scenarioId, characterId, target, selections, CancellationToken.None);
                    SessionCoordinator opened = await _composition.OpenLocalSessionAsync(CancellationToken.None);
                    LocalMatchSnapshot? freshMatch = _composition.CurrentProductMatch;
                    _openingSession = null; _openingMatchId = null; _openingRoundId = null;
                    if (freshMatchRequest && selections != null && freshMatch != null &&
                        opened.TryConsumeFreshOpening(out _openingVersion, out _openingSequence))
                    {
                        FreshOpeningOriginsObserved++;
                        _openingSession = opened;
                        _openingMatchId = freshMatch.MatchId;
                        _openingRoundId = freshMatch.RoundId;
                    }
                }
                catch (LocalTableUnavailableException)
                {
                    if (_composition.IsTerminal) return TerminalStartResult();
                    RecordLiteFailure(LocalGameStartResult.LocalHostUnavailableCode);
                    return LocalGameStartResult.Failed(LocalGameStartResult.LocalHostUnavailableCode);
                }
                catch (OperationCanceledException)
                {
                    // A real cancellation is benign only when the composition is still
                    // healthy. If the same cancellation raced a terminal quarantine or a
                    // shutdown, expose the terminal result instead of hiding it.
                    if (_composition.IsTerminal) return TerminalStartResult();
                    if (_composition.IsShutdownInProgress) return LocalGameStartResult.Busy();
                    RecordLiteFailure("LOCAL_GAME_START_CANCELLED");
                    return LocalGameStartResult.Cancelled();
                }
                catch (LocalTableException ex)
                {
                    // The accepted host classifies its own failure. Only a genuinely
                    // unavailable host maps to LOCAL_HOST_UNAVAILABLE; lease conflicts
                    // and corrupt saves keep their own stable codes so the UI never
                    // hides them as a missing host. No catch here deletes a save,
                    // releases another owner's lease or opens a replacement room.
                    if (_composition.IsTerminal) return TerminalStartResult();
                    if (_composition.IsShutdownInProgress) return LocalGameStartResult.Busy();
                    Debug.LogWarning($"LOCAL_HOST_START_FAILED: kind={ex.ErrorKind}");
                    RecordLiteFailure(MapLocalHostFailure(ex.ErrorKind));
                    return LocalGameStartResult.Failed(MapLocalHostFailure(ex.ErrorKind));
                }
                catch (Exception)
                {
                    // Quarantined composition and other unexpected failures surface as
                    // one stable generic code. They are never mapped to
                    // LOCAL_HOST_UNAVAILABLE and never clear saves or silently open a
                    // new room.
                    if (_composition.IsTerminal) return TerminalStartResult();
                    if (_composition.IsShutdownInProgress) return LocalGameStartResult.Busy();
                    RecordLiteFailure(LocalGameStartResult.LocalHostStartFailedCode);
                    return LocalGameStartResult.Failed(LocalGameStartResult.LocalHostStartFailedCode);
                }

                if (_currentScene != sceneAtStart ||
                    Interlocked.Read(ref _navigationGeneration) != generationAtStart)
                {
                    // The user left the lobby (or began another navigation, including a
                    // same-scene reload) while the open was in flight. Do not yank the UI
                    // to Table late; release the already-opened session so no host, actor
                    // or file lock is orphaned. A quarantine during that release is a
                    // terminal result, never a benign cancellation.
                    ShutdownResult abandon = await _composition.ShutdownAsync("OPEN_ABANDONED");
                    if (IsTerminalShutdown(abandon) || _composition.IsTerminal)
                    {
                        return TerminalStartResult();
                    }

                    return LocalGameStartResult.Cancelled();
                }

                SceneLoadOutcome loadOutcome = await LoadForStartOwnerAsync(SceneId.Table);
                if (loadOutcome == SceneLoadOutcome.Busy)
                {
                    // Another navigation owner holds the transition. Returning Busy is
                    // deliberate: this start must not shut down a session the other owner
                    // (for example ReturnToMenu) is already draining.
                    Debug.LogWarning("NAV_BUSY: Table scene load deferred to the active navigation owner");
                    return LocalGameStartResult.Busy();
                }

                if (loadOutcome != SceneLoadOutcome.Loaded)
                {
                    ShutdownResult cleanup = await _composition.ShutdownAsync("TABLE_SCENE_LOAD_FAILED");
                    if (IsTerminalShutdown(cleanup) || _composition.IsTerminal)
                    {
                        return TerminalStartResult();
                    }

                    RecordLiteFailure(LocalGameStartResult.TableSceneUnavailableCode);
                    return LocalGameStartResult.Failed(LocalGameStartResult.TableSceneUnavailableCode);
                }

                if (_composition.IsTerminal)
                {
                    return TerminalStartResult();
                }

                _lastCharacterId = characterId;
                _lastAutoOpenedSettlementRoundId = null;
                _pendingSettlementRoundId = null;
                _pendingSettlementMatchId = null;
                _uncertainSettlementRoundId = null;
                _settlementRecordUncertain = false;
                _settlementRejected = false; _settlementObservedVersion = 0; _settlementRejectedVersion = 0;
                _settlementLoadRetryAt = 0; _settlementSession = null;
                _lastRoundSettlementSummary = null;
                if (_composition.Config.localLiteMode)
                    LocalLiteRunContext.RecordStage(scenarioId, "table");

                keepOpeningGrant = true;

                return LocalGameStartResult.Started();
            }
            finally
            {
                if (!keepOpeningGrant) { _openingSession = null; _openingMatchId = null; _openingRoundId = null; }
                // Only the owner that acquired the gate may release it.
                Volatile.Write(ref _startInFlight, 0);
            }
        }

        private LocalGameStartResult TerminalStartResult() =>
            LocalGameStartResult.Terminal(LocalGameStartResult.LocalHostTerminalCode);

        private void RecordLiteFailure(string code)
        {
            if (!_composition.Config.localLiteMode) return;
            LocalLiteRunContext.SetPublicError(code);
            LocalLiteRunContext.RecordStage(LocalLiteRunContext.CurrentCaseId, "failed-" + code);
        }

        /// <summary>
        /// Stable UI mapping of the accepted host's error kinds. UI never receives
        /// exception text, save paths, tickets or lease owner identities.
        /// </summary>
        private static string MapLocalHostFailure(LocalTableErrorKind kind)
        {
            switch (kind)
            {
                case LocalTableErrorKind.Unavailable:
                    return LocalGameStartResult.LocalHostUnavailableCode;
                case LocalTableErrorKind.LeaseConflict:
                    return LocalGameStartResult.LocalHostLeaseConflictCode;
                case LocalTableErrorKind.CorruptState:
                    return LocalGameStartResult.LocalHostSaveCorruptCode;
                case LocalTableErrorKind.InvalidOptions:
                case LocalTableErrorKind.ChannelClosed:
                default:
                    return LocalGameStartResult.LocalHostStartFailedCode;
            }
        }

        private static bool IsTerminalShutdown(ShutdownResult result)
        {
            if (result == null) return true;
            if (result.Quarantined) return true;
            return result.Outcome != ShutdownOutcome.Completed &&
                   result.Outcome != ShutdownOutcome.AlreadyIncomplete;
        }

        public async Task<bool> LoadAsync(SceneId sceneId)
        {
            return await TryLoadAsync(sceneId) == SceneLoadOutcome.Loaded;
        }

        /// <summary>
        /// Public scene-load entry that preserves the difference between a rejected
        /// (Busy) transition and a genuinely failed load. Every accepted navigation
        /// intent advances the generation so an in-flight local start cannot complete
        /// late into Table, including a same-scene reload.
        /// </summary>
        public async Task<SceneLoadOutcome> TryLoadAsync(SceneId sceneId)
        {
            _openingSession = null; _openingMatchId = null; _openingRoundId = null;
            Interlocked.Increment(ref _navigationGeneration);

            if (_isTransitioning)
            {
                Debug.LogWarning($"NAV_BUSY: Transition already in progress, rejecting load to {sceneId}");
                return SceneLoadOutcome.Busy;
            }

            _isTransitioning = true;
            UiInputLifecycle.Instance.OnTransition();

            try
            {
                return await LoadAsyncInternal(sceneId) ? SceneLoadOutcome.Loaded : SceneLoadOutcome.Failed;
            }
            finally
            {
                _isTransitioning = false;
                UiInputLifecycle.Instance.TransitionEnd();
            }
        }

        private async Task<SceneLoadOutcome> LoadForStartOwnerAsync(SceneId sceneId)
        {
            if (_isTransitioning)
            {
                return SceneLoadOutcome.Busy;
            }

            _isTransitioning = true;
            UiInputLifecycle.Instance.OnTransition();

            try
            {
                return await LoadAsyncInternal(sceneId) ? SceneLoadOutcome.Loaded : SceneLoadOutcome.Failed;
            }
            finally
            {
                _isTransitioning = false;
                UiInputLifecycle.Instance.TransitionEnd();
            }
        }

        private async Task<bool> LoadAsyncInternal(SceneId sceneId)
        {
            try
            {
                string sceneName = sceneId.ToString();
                AsyncOperation op = SceneManager.LoadSceneAsync(sceneName, LoadSceneMode.Single);
                if (op == null)
                {
                    Debug.LogError($"SCENE_LOAD_FAILED:{sceneId}:AsyncOperation was null");
                    return false;
                }

                var tcs = new TaskCompletionSource<bool>();
                op.completed += _ => tcs.SetResult(true);
                await tcs.Task;

                _currentScene = sceneId;
                Debug.Log($"SCENE_LOAD_COMPLETED:{sceneId}");
                if (AppRoot.Instance != null && AppRoot.Instance.Lifecycle != null && !AppRoot.Instance.Lifecycle.IsPaused && UiInputLifecycle.Instance.IsPaused)
                {
                    UiInputLifecycle.Instance.OnResume();
                }
                SceneLoaded?.Invoke(sceneId);

                // Update BackRouter scene back action
                UpdateBackRouterForScene(sceneId);
                return true;
            }
            catch (Exception ex)
            {
                Debug.LogError($"SCENE_LOAD_FAILED:{sceneId}:{ex.Message}");
                return false;
            }
        }

        public async Task<bool> ReturnToMenuAsync()
        {
            _openingSession = null; _openingMatchId = null; _openingRoundId = null;
            // A menu intent invalidates any in-flight local start before shutdown
            // begins, even if the scene name later returns to Lobby.
            Interlocked.Increment(ref _navigationGeneration);

            if (_isTransitioning)
            {
                Debug.LogWarning("NAV_BUSY: Already transitioning");
                return false;
            }

            _isTransitioning = true;
            UiInputLifecycle.Instance.OnTransition();

            try
            {
                ShutdownResult result = await _composition.ShutdownAsync("RETURN_TO_MENU");
                if (!result.MenuAllowed)
                {
                    if (_composition.Config.localLiteMode)
                        LocalLiteRunContext.SetPublicError("LOCAL_ROOM_CLOSE_FAILED");
                    Debug.LogWarning($"NAV_BLOCKED: Shutdown outcome {result.Outcome} disallowed menu");
                    return false;
                }
                await _composition.EndProductMatchAsync(CancellationToken.None);
                _currentRoundRecorded = false;
                _lastAutoOpenedSettlementRoundId = null;
                _pendingSettlementRoundId = null;
                _pendingSettlementMatchId = null;
                _uncertainSettlementRoundId = null;
                _settlementRecordUncertain = false;
                _settlementRejected = false; _settlementObservedVersion = 0; _settlementRejectedVersion = 0;
                _lastRoundSettlementSummary = null;
                bool loaded = await LoadAsyncInternal(SceneId.Menu);
                if (loaded && _composition.Config.localLiteMode)
                {
                    if (!LocalLiteRunContext.RecordStage(LocalLiteRunContext.CurrentCaseId, "menu"))
                        UnityEngine.Object.FindObjectOfType<MenuPresenter>()?.ShowLiteError("LOCAL_LITE_DIAGNOSTICS_UNAVAILABLE");
                }
                return loaded;
            }
            finally
            {
                _isTransitioning = false;
                UiInputLifecycle.Instance.TransitionEnd();
            }
        }

        public void RequestQuit()
        {
            Debug.Log("QUIT_REQUESTED: Initiating application shutdown.");
            _composition.ShutdownAsync("APP_QUIT").ContinueWith(task =>
            {
                if (task.IsFaulted || task.IsCanceled)
                {
                    Debug.LogError($"QUIT_SHUTDOWN_FAULT: Shutdown task faulted or canceled: {task.Exception}");
#if UNITY_EDITOR
                    UnityEditor.EditorApplication.isPlaying = false;
#else
                    Application.Quit(11);
#endif
                    return;
                }

                ShutdownResult result = task.Result;
                Debug.Log($"QUIT_SHUTDOWN_RESULT: Outcome={result.Outcome}, Quarantined={result.Quarantined}, MenuAllowed={result.MenuAllowed}");

                if (result.Outcome != ShutdownOutcome.Completed || result.Quarantined)
                {
                    Debug.LogError($"SMOKE_ERROR: Application shutdown failed or quarantined: {result.Outcome} (Quarantined={result.Quarantined})");
#if UNITY_EDITOR
                    UnityEditor.EditorApplication.isPlaying = false;
#else
                    Application.Quit(13);
#endif
                    return;
                }

                Debug.Log("SMOKE_SUCCESS: Application shutdown completed cleanly.");
#if UNITY_EDITOR
                UnityEditor.EditorApplication.isPlaying = false;
#else
                Application.Quit(0);
#endif
            }, TaskScheduler.FromCurrentSynchronizationContext());
        }

        private sealed class PreparedOpening : ILocalLiteOpeningPreparation, ILocalLiteOpeningPreparationFeedback
        {
            private readonly LocalOpeningPreparation _authority;

            public PreparedOpening(LocalOpeningPreparation authority) => _authority = authority;

            public long RemainingMilliseconds => _authority.RemainingMilliseconds;
            public int ReadyCount => _authority.ReadyCount;
            public bool CanFinalize => _authority.CanFinalize;
            public LocalLiteOpeningRejection LastRejection { get; private set; }
            public bool SubmitOwn(ShuffleTarget? target, bool seeThrough)
            {
                LocalOpeningSubmitResult result = _authority.SubmitHuman(target, seeThrough);
                LastRejection = result switch
                {
                    LocalOpeningSubmitResult.Accepted => LocalLiteOpeningRejection.None,
                    LocalOpeningSubmitResult.Expired => LocalLiteOpeningRejection.Expired,
                    LocalOpeningSubmitResult.InvalidTarget => LocalLiteOpeningRejection.InvalidTarget,
                    LocalOpeningSubmitResult.AlreadySubmitted => LocalLiteOpeningRejection.AlreadySubmitted,
                    LocalOpeningSubmitResult.Frozen => LocalLiteOpeningRejection.Frozen,
                    _ => LocalLiteOpeningRejection.Unknown
                };
                return result == LocalOpeningSubmitResult.Accepted;
            }
            public IReadOnlyList<ShuffleSelection?> Freeze() => _authority.FinalizeSelections();
        }

        public void UpdateBackRouterForScene(SceneId sceneId)
        {
            switch (sceneId)
            {
                case SceneId.Boot:
                    _backRouter.SetSceneBackHandler(null, isBoot: true);
                    break;
                case SceneId.Menu:
                    _backRouter.SetSceneBackHandler(() =>
                    {
                        var modal = UnityEngine.Object.FindFirstObjectByType<ModalPresenter>(FindObjectsInactive.Include);
                        if (modal != null && !modal.IsOpen)
                        {
                            modal.ShowConfirmation("提示", "确定要退出游戏吗？", () =>
                            {
                                Debug.Log("QUIT_CONFIRMED: Application quit confirmed by user.");
                                RequestQuit();
                            }, () => { });
                        }
                        else if (modal == null)
                        {
                            RequestQuit();
                        }
                    }, isBoot: false);
                    _backRouter.SetMenuQuitHandler(() => RequestQuit());
                    break;
                case SceneId.Lobby:
                    _backRouter.SetSceneBackHandler(() =>
                    {
                        _ = ReturnToMenuAsync();
                    }, isBoot: false);
                    _backRouter.SetMenuQuitHandler(null);
                    break;
                case SceneId.Table:
                    _backRouter.SetSceneBackHandler(() =>
                    {
                        var table = UnityEngine.Object.FindFirstObjectByType<Mahjong.Unity.Table.TablePresenter>();
                        if (table != null && table.TryHandleV3Back()) return;
                        _ = ReturnToMenuAsync();
                    }, isBoot: false);
                    _backRouter.SetMenuQuitHandler(null);
                    break;
                case SceneId.Spectator:
                    _backRouter.SetSceneBackHandler(() =>
                    {
                        _ = ReturnToMenuAsync();
                    }, isBoot: false);
                    _backRouter.SetMenuQuitHandler(null);
                    break;
                case SceneId.Settlement:
                    _backRouter.SetSceneBackHandler(() =>
                    {
                        _ = ReturnToMenuAsync();
                    }, isBoot: false);
                    _backRouter.SetMenuQuitHandler(null);
                    break;
                default:
                    _backRouter.SetSceneBackHandler(null, isBoot: false);
                    _backRouter.SetMenuQuitHandler(null);
                    break;
            }
        }
    }
}
