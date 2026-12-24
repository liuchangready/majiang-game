#nullable enable
using System;
using System.Collections.Generic;
using System.Text;
using TMPro;
using UnityEngine;
using UnityEngine.UI;
using Mahjong.Client;
using Mahjong.Contracts.Wire;
using Mahjong.Unity.UI;
using Mahjong.Unity.UI.Session;

namespace Mahjong.Unity.Spectator
{
    public sealed class SettlementPresenter : MonoBehaviour
    {
        private const double AutoContinueSeconds = 5;
        private const double FourWindsNoticeSeconds = 1.5;
        [SerializeField] private TextMeshProUGUI? _titleText;
        [SerializeField] private TextMeshProUGUI? _roundInfoText;
        [SerializeField] private TextMeshProUGUI? _winSummaryText;
        [SerializeField] private TextMeshProUGUI? _yakuListText;
        [SerializeField] private TextMeshProUGUI? _scoreBreakdownText;
        [SerializeField] private TextMeshProUGUI? _paymentsText;
        [SerializeField] private TextMeshProUGUI? _newScoresText;
        [SerializeField] private GameObject? _matchSummaryRoot;
        [SerializeField] private TextMeshProUGUI? _matchRankingsText;
        [SerializeField] private PrivateLedgerPresenter? _privateLedger;
        [SerializeField] private ConnectionBannerPresenter? _connectionBanner;
        [SerializeField] private GameObject? _incompatibleBannerRoot;
        [SerializeField] private TextMeshProUGUI? _incompatibleBannerText;
        [SerializeField] private Button? _backButton;
        private Button? _restartButton;
        private bool _localLiteMode;
        private bool _restarting;
        private bool _returningToMenu;
        private ILocalLiteOpeningPreparation? _activePreparation;
        private LocalLiteOpeningPreparationDialog? _openingDialog;
        private long _continuationEpoch;
        private bool _matchFinished;
        private bool _settlementReady;
        private bool _authorityCanContinue;
        private ulong? _lastControlEpoch;
        private string? _pendingContinuationRoundId;
        private SessionBindingView? _settlementBinding;
        private SessionBindingView? _revokedSettlementBinding;
        private string? _revokedRoundId, _revokedPendingRoundId;
        private double _revokedContinueAt, _revokedCountdownStart;
        private bool _revokedCountdownFast;
        private string? _countdownRoundId;
        private double _continueAt = double.PositiveInfinity;
        private double _countdownStartedAt;
        private bool _countdownFast;
        private string? _countdownTitlePrefix;
        private string? _scoreRoundId;
        private long[]? _scoreFrom, _scoreTo;
        private bool _scoreMotion;
        private double _scoreStartedAt;
        private RectTransform? _settlementPanel;
        private CanvasGroup? _settlementPanelGroup;
        private Vector2 _settlementPanelPosition;
        private float _paymentsBaseAlpha = 1f;
        private double _settlementEntranceAt;
        private string? _mergedRoundId;
        private readonly List<PublicEventEnvelope> _mergedEvents = new List<PublicEventEnvelope>();
        private bool _mergedConflict;
        private ulong _lastSettlementEventSequence;
        private int _scoreDealer = -1, _scoreWinner = -1;
        private uint? _settlementHonba, _settlementSticks;
        private readonly bool[] _scorePayers = new bool[4];
        private int[]? _rankingSeats;
        private long[]? _rankingScores;
        private string _rankingReason = string.Empty;
        private double _rankingStartedAt;
        private bool _rankingMotion;

        private IAppNavigation? _navigation;
        private ISessionView? _sessionView;
        private long _lastGeneration = -1;
        private long _lastAcceptanceSequence;
        private string? _lastLiteSettlementRound;
        private readonly FocusRouter _focusRouter = new FocusRouter();

        public TextMeshProUGUI? TitleText => _titleText;
        public TextMeshProUGUI? RoundInfoText => _roundInfoText;
        public TextMeshProUGUI? WinSummaryText => _winSummaryText;
        public TextMeshProUGUI? YakuListText => _yakuListText;
        public TextMeshProUGUI? ScoreBreakdownText => _scoreBreakdownText;
        public TextMeshProUGUI? PaymentsText => _paymentsText;
        public TextMeshProUGUI? NewScoresText => _newScoresText;
        public string? CurrentRoundInfoSummary => _roundInfoText != null ? _roundInfoText.text : null;
        public string? CurrentPaymentsSummary => _paymentsText != null ? _paymentsText.text : null;
        public string? CurrentNewScoresSummary => _newScoresText != null ? _newScoresText.text : null;
        public GameObject? MatchSummaryRoot => _matchSummaryRoot;
        public TextMeshProUGUI? MatchRankingsText => _matchRankingsText;
        public PrivateLedgerPresenter? PrivateLedger => _privateLedger;
        public ConnectionBannerPresenter? ConnectionBanner => _connectionBanner;
        public GameObject? IncompatibleBannerRoot => _incompatibleBannerRoot;
        public TextMeshProUGUI? IncompatibleBannerText => _incompatibleBannerText;
        public Button? BackButton => _backButton;

        public void Configure(
            TextMeshProUGUI? titleText = null,
            TextMeshProUGUI? roundInfoText = null,
            TextMeshProUGUI? winSummaryText = null,
            TextMeshProUGUI? yakuListText = null,
            TextMeshProUGUI? scoreBreakdownText = null,
            TextMeshProUGUI? paymentsText = null,
            TextMeshProUGUI? newScoresText = null,
            GameObject? matchSummaryRoot = null,
            TextMeshProUGUI? matchRankingsText = null,
            PrivateLedgerPresenter? privateLedger = null,
            ConnectionBannerPresenter? connectionBanner = null,
            GameObject? incompatibleBannerRoot = null,
            TextMeshProUGUI? incompatibleBannerText = null,
            Button? backButton = null)
        {
            if (titleText != null) _titleText = titleText;
            if (roundInfoText != null) _roundInfoText = roundInfoText;
            if (winSummaryText != null) _winSummaryText = winSummaryText;
            if (yakuListText != null) _yakuListText = yakuListText;
            if (scoreBreakdownText != null) _scoreBreakdownText = scoreBreakdownText;
            if (paymentsText != null) _paymentsText = paymentsText;
            if (newScoresText != null) _newScoresText = newScoresText;
            if (matchSummaryRoot != null) _matchSummaryRoot = matchSummaryRoot;
            if (matchRankingsText != null) _matchRankingsText = matchRankingsText;
            if (privateLedger != null) _privateLedger = privateLedger;
            if (connectionBanner != null) _connectionBanner = connectionBanner;
            if (incompatibleBannerRoot != null) _incompatibleBannerRoot = incompatibleBannerRoot;
            if (incompatibleBannerText != null) _incompatibleBannerText = incompatibleBannerText;
            if (backButton != null) _backButton = backButton;
        }

        public void Initialize(IAppNavigation navigation, ISessionView? sessionView = null)
        {
            // AppRoot and the scene binding can initialize the same presenter in
            // the same frame. Preserve the consumed score bridge and deadline.
            if (ReferenceEquals(_navigation, navigation) && ReferenceEquals(_sessionView, sessionView) &&
                _localLiteMode == LocalLiteRunContext.Enabled) return;
            _navigation = navigation;
            _localLiteMode = LocalLiteRunContext.Enabled;
            if (_localLiteMode && _restartButton != null)
                SetLiteLabel(_restartButton, (navigation as ILocalLiteMatchNavigation)?.CurrentMatchProgress != null ? "确定" : "再开一局",
                    (navigation as ILocalLiteMatchNavigation)?.CurrentMatchProgress != null ? "Confirm" : "New round");
            Rebind(sessionView);
        }

        public void Rebind(ISessionView? sessionView)
        {
            if (_sessionView != null)
            {
                _sessionView.Changed -= OnSessionChanged;
            }

            _sessionView = sessionView;
            _lastGeneration = -1;
            _lastAcceptanceSequence = 0;
            _revokedSettlementBinding = null;
            _revokedRoundId = null; _revokedPendingRoundId = null;
            ClearDisplay();

            if (isActiveAndEnabled && _sessionView != null)
            {
                _sessionView.Changed += OnSessionChanged;
                UpdateSessionState(_sessionView.Current);
            }
        }

        private void OnEnable()
        {
            if (_sessionView != null)
            {
                _sessionView.Changed -= OnSessionChanged;
                _sessionView.Changed += OnSessionChanged;
                UpdateSessionState(_sessionView.Current);
            }
        }

        private void OnDisable()
        {
            if (_sessionView != null)
            {
                _sessionView.Changed -= OnSessionChanged;
            }
            ClearDisplay();
        }

        private void Start()
        {
            EnsurePointerLifecycleTrigger(_backButton);
            if (_localLiteMode && _backButton != null) ConfigureLiteActions();
            if (_sessionView != null) UpdateSessionState(_sessionView.Current);
            if (_backButton != null)
            {
                _backButton.onClick.AddListener(OnBackClicked);
            }

            var selectables = new List<Selectable>();
            if (_backButton != null) selectables.Add(_backButton);
            var canvas = GetComponentInParent<Canvas>();
            if (canvas != null)
            {
                foreach (var s in canvas.GetComponentsInChildren<Selectable>(true))
                {
                    if (!selectables.Contains(s)) selectables.Add(s);
                }
            }
            _focusRouter.RegisterSelectables(selectables);

            Button? defaultButton = _localLiteMode && _restartButton != null &&
                                    _restartButton.gameObject.activeInHierarchy && _countdownRoundId != null
                ? _restartButton : _backButton;
            if (defaultButton != null)
            {
                if (UnityEngine.EventSystems.EventSystem.current != null)
                {
                    UnityEngine.EventSystems.EventSystem.current.SetSelectedGameObject(defaultButton.gameObject);
                }
                else
                {
                    defaultButton.Select();
                }
            }
        }

        private ClubSettlementView? _club;
        private string? _clubRevision;
        private ulong? _clubControl;

        private void CloseClub()
        {
            _club?.Dispose();
            _club = null;
            _clubRevision = null;
            _clubControl = null;
        }

        private void ResetClubClock(float delay)
        {
            if (!_settlementReady || _matchFinished || _countdownRoundId == null || _activePreparation != null ||
                _restarting || _returningToMenu || _pendingContinuationRoundId != null) return;
            _countdownStartedAt = Time.realtimeSinceStartupAsDouble + delay;
            _continueAt = _countdownStartedAt + (_countdownFast ? FourWindsNoticeSeconds : AutoContinueSeconds);
        }

        private void RefreshClub(SessionViewState state, RoundSettlementView? round)
        {
            if (!_localLiteMode || Application.platform != RuntimePlatform.WindowsPlayer ||
                LocalLiteRunContext.UseLegacyTableUi || _restartButton == null ||
                round == null || round.Kind == WinKind.None || _mergedConflict || state.Binding?.Role != 1 ||
                state.Binding.SeatId is < 0 or > 3 || state.State != TableConnectionState.Ready ||
                (round.Kind != WinKind.Draw && round.WinnerSeat is < 0 or > 3))
            {
                CloseClub();
                return;
            }
            var view = SettlementViewModel.GetAuthorizedMatchView(state);
            if (view == null || view.SettlementRoundId != round.RoundId) { CloseClub(); return; }
            var board = (state.PublicSnapshot?.RoundId ?? state.PlayerSnapshot?.RoundId) == round.RoundId ? view.Board : null;
            var owner = _authorityCanContinue && state.PlayerSnapshot?.RoundId == round.RoundId
                ? state.PlayerSnapshot.PrivateView : null;
            var summary = _authorityCanContinue ? (_navigation as ILocalLiteMatchNavigation)?.CurrentMatchProgress?.LastRoundSettlement
                ?? (_navigation as ILocalLiteRoundSettlementSource)?.LastRoundSettlement : null;
            if (summary?.RoundId != round.RoundId) summary = null;
            // Repeated session notifications must not rewind the animation or extend the countdown.
            string revision = $"{summary?.RevealedFaces?.Count}/{_mergedEvents.Count}/{_lastSettlementEventSequence}/{_matchFinished}/{_authorityCanContinue}/" +
                $"{board?.DealerSeat}/{owner?.ClosedTiles.Count}/{round.Score}/{round.Kind}/{round.Yaku.Count}/" +
                string.Join(",", _scoreTo ?? Array.Empty<long>()) + "/" + string.Join(",", _rankingSeats ?? Array.Empty<int>()) +
                "/" + string.Join(",", _rankingScores ?? Array.Empty<long>()) + "/" + string.Join(",", summary?.TotalDeltas ?? Array.Empty<long>());
            if (_club != null && _club.RoundId == round.RoundId && _clubRevision == revision && _clubControl == _lastControlEpoch) return;
            bool fresh = _club == null || _club.RoundId != round.RoundId;
            CloseClub();
            try
            {
                var data = new ClubSettlementData(round,state.Binding.SeatId,board,owner,summary,_scoreFrom,
                    _matchFinished,_rankingSeats,_rankingScores,PlayerPrefs.GetInt("LocalLite.AutoSortHand",1)!=0);
                _club = new ClubSettlementView(data,BeginNextRound,LeaveSettlement,ResetClubClock);
                _clubRevision = revision;
                _clubControl = _lastControlEpoch;
                if (fresh && !_countdownFast && _countdownStartedAt > 0 &&
                    Time.realtimeSinceStartupAsDouble - _countdownStartedAt < .5) ResetClubClock(_club.ReadingDelay);
            }
            catch (Exception ex)
            {
                CloseClub();
                Debug.LogException(ex);
            }
        }

        private void Update()
        {
            if (_club != null)
            {
                if (_club.Peeking && !double.IsInfinity(_continueAt)) _continueAt += Time.unscaledDeltaTime;
                _club.Tick(Time.realtimeSinceStartupAsDouble,_continueAt,
                    _settlementReady && !_restarting && !_returningToMenu && _activePreparation == null &&
                    _pendingContinuationRoundId == null && _restartButton != null && _restartButton.interactable,
                    _restarting ? "准备下一局…" : _pendingContinuationRoundId != null ? "确认中…" :
                    !_matchFinished && !_authorityCanContinue ? "等待本家控制权" : null);
            }
            RefreshCountdownTitle();
            RenderSettlementEntrance();
            RenderAnimatedScores();
            RenderRankingRows();
            ReconcilePendingContinuation();
            if (Time.realtimeSinceStartupAsDouble < _continueAt) return;
            if (!_settlementReady) return;
            _continueAt = double.PositiveInfinity;
            if ((_navigation as ILocalLiteMatchNavigation)?.CurrentMatchProgress is { Finished: false })
                BeginNextRound();
        }

        private void ReconcilePendingContinuation()
        {
            if (_restarting || _matchFinished || !_settlementReady || _settlementBinding == null ||
                string.IsNullOrEmpty(_pendingContinuationRoundId) ||
                _navigation is not ILocalLiteContinuationReconciliation reconciliation) return;
            var evidence = reconciliation.CheckContinuation(_pendingContinuationRoundId!, _settlementBinding.SessionId,
                _settlementBinding.RoomId, _settlementBinding.ScopeId, _settlementBinding.AccountId,
                _settlementBinding.OwnerEpoch, _settlementBinding.BindingEpoch, _settlementBinding.ConnectionEpoch);
            if (evidence == LocalLiteContinuationEvidence.NotStarted)
            {
                _pendingContinuationRoundId = null;
                if (_restartButton != null && _restartButton.isActiveAndEnabled) _restartButton.interactable = true;
                if (_titleText != null) _titleText.text = "下局未开始，可以重试";
            }
            else if (evidence == LocalLiteContinuationEvidence.Terminal)
            {
                if (_restartButton != null) _restartButton.interactable = false;
            }
        }

        private void RefreshCountdownTitle()
        {
            if (_titleText == null || _countdownTitlePrefix == null || double.IsInfinity(_continueAt)) return;
            double remaining = Math.Max(0, _continueAt - Time.realtimeSinceStartupAsDouble);
            _titleText.text = _countdownTitlePrefix + $"（{remaining:0.0} 秒后开始下局）";
        }

        private void OnDestroy()
        {
            if (_backButton != null)
            {
                _backButton.onClick.RemoveListener(OnBackClicked);
            }
            if (_restartButton != null)
            {
                _restartButton.onClick.RemoveListener(OnRestartClicked);
                Destroy(_restartButton.gameObject);
            }
            if (_sessionView != null)
            {
                _sessionView.Changed -= OnSessionChanged;
            }
        }

        private void OnSessionChanged(object? sender, SessionViewState state)
        {
            if (!ReferenceEquals(sender, _sessionView))
            {
                return;
            }
            if (!isActiveAndEnabled)
            {
                return;
            }
            UpdateSessionState(state);
        }

        public void UpdateSessionState(SessionViewState? state)
        {
            if (state == null)
            {
                ClearDisplay();
                return;
            }

            if (state.Generation < _lastGeneration && _lastGeneration != -1)
            {
                return;
            }
            bool newerGeneration = state.Generation > _lastGeneration;
            if (!newerGeneration && state.AcceptanceSequence > 0 && state.AcceptanceSequence < _lastAcceptanceSequence) return;

            if (_localLiteMode)
            {
                SessionBindingView? binding = state.Binding;
                if (binding == null)
                {
                    if (_settlementBinding != null)
                    {
                        _revokedSettlementBinding = _settlementBinding;
                        _revokedRoundId = _countdownRoundId;
                        _revokedPendingRoundId = _restarting ? _countdownRoundId : _pendingContinuationRoundId;
                        _revokedCountdownStart = _countdownStartedAt;
                        _revokedCountdownFast = _countdownFast;
                        _revokedContinueAt = _activePreparation != null && double.IsInfinity(_continueAt) && _countdownStartedAt > 0
                            ? _countdownStartedAt + (_countdownFast ? FourWindsNoticeSeconds : AutoContinueSeconds) : _continueAt;
                    }
                    if (newerGeneration) _lastAcceptanceSequence = 0;
                    _lastGeneration = state.Generation;
                    if (state.AcceptanceSequence > 0) _lastAcceptanceSequence = state.AcceptanceSequence;
                    ClearDisplay();
                    if (_restartButton != null) _restartButton.gameObject.SetActive(false);
                    return;
                }
                if (_revokedSettlementBinding != null && SameSettlementSession(_revokedSettlementBinding, binding) &&
                    (binding.OwnerEpoch < _revokedSettlementBinding.OwnerEpoch ||
                     binding.BindingEpoch < _revokedSettlementBinding.BindingEpoch ||
                     binding.ConnectionEpoch < _revokedSettlementBinding.ConnectionEpoch ||
                     (binding.OwnerEpoch == _revokedSettlementBinding.OwnerEpoch &&
                      binding.BindingEpoch == _revokedSettlementBinding.BindingEpoch &&
                      binding.ConnectionEpoch == _revokedSettlementBinding.ConnectionEpoch))) return;
                if (_revokedSettlementBinding != null && SameSettlementSession(_revokedSettlementBinding, binding))
                {
                    string? incomingRound = state.PublicSnapshot?.View?.SettlementRoundId ?? state.PlayerSnapshot?.PublicView?.SettlementRoundId;
                    if (!string.IsNullOrEmpty(_revokedRoundId) && _revokedRoundId == incomingRound)
                    {
                        _countdownRoundId = _revokedRoundId; _continueAt = _revokedContinueAt;
                        _countdownStartedAt = _revokedCountdownStart; _countdownFast = _revokedCountdownFast;
                        _pendingContinuationRoundId = _revokedPendingRoundId;
                    }
                }
                _revokedSettlementBinding = null; _revokedRoundId = null; _revokedPendingRoundId = null;
                if (_settlementBinding != null && !SameSettlementBinding(_settlementBinding, binding))
                {
                    bool sameSession = SameSettlementSession(_settlementBinding, binding);
                    if (sameSession && (binding.OwnerEpoch < _settlementBinding.OwnerEpoch ||
                        binding.BindingEpoch < _settlementBinding.BindingEpoch ||
                        binding.ConnectionEpoch < _settlementBinding.ConnectionEpoch)) return;
                    string? oldRound = _countdownRoundId;
                    double deadline = _continueAt, started = _countdownStartedAt;
                    bool fast = _countdownFast;
                    bool hadPreparation = _activePreparation != null;
                    string? pending = _restarting ? oldRound : _pendingContinuationRoundId;
                    ClearDisplay();
                    string? incomingRound = state.PublicSnapshot?.View?.SettlementRoundId ?? state.PlayerSnapshot?.PublicView?.SettlementRoundId;
                    if (sameSession && !string.IsNullOrEmpty(oldRound) && oldRound == incomingRound)
                    {
                        if (hadPreparation && double.IsInfinity(deadline) && started > 0)
                            deadline = started + (fast ? FourWindsNoticeSeconds : AutoContinueSeconds);
                        _countdownRoundId = oldRound; _continueAt = deadline;
                        _countdownStartedAt = started; _countdownFast = fast;
                        _pendingContinuationRoundId = pending;
                    }
                }
                _settlementBinding = binding;
                var privateView = state.PlayerSnapshot?.PrivateView;
                var control = privateView?.Control;
                bool privateMatches = state.PlayerSnapshot?.SessionId == binding.SessionId && privateView?.Seat == binding.SeatId;
                if (binding.Role == 1 && privateMatches && control != null)
                {
                    if (_lastControlEpoch.HasValue && control.ControlEpoch < _lastControlEpoch.Value) return;
                    if (_lastControlEpoch.HasValue && control.ControlEpoch != _lastControlEpoch.Value)
                    {
                        _continuationEpoch++;
                        if (_activePreparation != null && double.IsInfinity(_continueAt) && _countdownStartedAt > 0)
                            _continueAt = _countdownStartedAt + (_countdownFast ? FourWindsNoticeSeconds : AutoContinueSeconds);
                        _activePreparation = null;
                        if (_openingDialog != null) Destroy(_openingDialog.gameObject);
                        _openingDialog = null;
                    }
                    _lastControlEpoch = control.ControlEpoch;
                }
                _authorityCanContinue = state.State == TableConnectionState.Ready &&
                    binding.Role == 1 && privateMatches && control is { ControlledByComputer: false };
            }
            if (newerGeneration) _lastAcceptanceSequence = 0;
            _lastGeneration = state.Generation;
            if (state.AcceptanceSequence > 0) _lastAcceptanceSequence = state.AcceptanceSequence;

            if (_connectionBanner != null)
            {
                _connectionBanner.UpdateState(state);
            }

            bool isIncompatible = state.State == TableConnectionState.Faulted &&
                !string.IsNullOrEmpty(state.LastError) &&
                (state.LastError.Contains("version", StringComparison.OrdinalIgnoreCase) ||
                 state.LastError.Contains("protocol", StringComparison.OrdinalIgnoreCase) ||
                 state.LastError.Contains("incompat", StringComparison.OrdinalIgnoreCase));

            if (isIncompatible)
            {
                if (_incompatibleBannerRoot != null) _incompatibleBannerRoot.SetActive(true);
                if (_incompatibleBannerText != null) _incompatibleBannerText.text = $"[严重警告] 服务端协议版本不兼容 ({state.LastError})";
            }
            else
            {
                if (_incompatibleBannerRoot != null) _incompatibleBannerRoot.SetActive(false);
            }

            SettlementViewModel settlement = SettlementModelExtractor.Extract(state);
            if (_localLiteMode)
            {
                PublicMatchView? authorized = SettlementViewModel.GetAuthorizedMatchView(state);
                string roundId = authorized?.SettlementRoundId ?? string.Empty;
                if (authorized == null)
                {
                    ClearDisplay();
                    if (_restartButton != null) _restartButton.gameObject.SetActive(false);
                    return;
                }
                if (authorized != null && !string.IsNullOrEmpty(roundId))
                {
                    ulong eventSequence = 0;
                    foreach (var item in authorized.SettlementEvents)
                        eventSequence = Math.Max(eventSequence, item.EventSeq);
                    if (_mergedRoundId != null && _mergedRoundId != roundId && eventSequence != 0 &&
                        _lastSettlementEventSequence != 0 && eventSequence < _lastSettlementEventSequence) return;
                    _lastSettlementEventSequence = Math.Max(_lastSettlementEventSequence, eventSequence);
                    string? snapshotRound = state.PublicSnapshot?.RoundId ?? state.PlayerSnapshot?.RoundId;
                    _scoreDealer = authorized.Board != null && string.Equals(snapshotRound, roundId, StringComparison.Ordinal)
                        ? authorized.Board.DealerSeat : -1;
                    _settlementHonba = authorized.Board != null && string.Equals(snapshotRound, roundId, StringComparison.Ordinal)
                        ? authorized.Board.Honba : null;
                    _settlementSticks = authorized.Board != null && string.Equals(snapshotRound, roundId, StringComparison.Ordinal)
                        ? authorized.Board.RiichiSticks : null;
                    if (!string.Equals(_mergedRoundId, roundId, StringComparison.Ordinal) || state.IsFullBaseline)
                    {
                        _mergedRoundId = roundId;
                        _mergedEvents.Clear();
                        _mergedConflict = false;
                    }
                    foreach (PublicEventEnvelope item in authorized.SettlementEvents)
                    {
                        bool duplicate = false;
                        foreach (PublicEventEnvelope previous in _mergedEvents)
                        {
                            if (previous.Equals(item)) { duplicate = true; break; }
                            if (item.EventSeq != 0 && previous.EventSeq == item.EventSeq)
                            { _mergedConflict = true; break; }
                        }
                        if (_mergedConflict) break;
                        if (!duplicate) _mergedEvents.Add(item.Clone());
                    }
                    RoundSettlementView? mergedRound = null;
                    if (_mergedConflict)
                    {
                        _scoreFrom = null; _scoreTo = null; _scoreMotion = false;
                    }
                    if (!_mergedConflict)
                    {
                        var merged = new PublicMatchView();
                        merged.SettlementEvents.Add(_mergedEvents);
                        mergedRound = SettlementViewModel.ExtractRoundFromView(merged, roundId);
                    }
                    settlement = new SettlementViewModel(mergedRound, settlement.Match, settlement.Ledger);
                }
                else
                {
                    _scoreFrom = null; _scoreTo = null; _scoreMotion = false;
                    _mergedRoundId = null; _mergedEvents.Clear(); _mergedConflict = false;
                }
            }
            if (_localLiteMode && settlement.Round != null && state.Binding != null &&
                !string.Equals(_scoreRoundId, settlement.Round.RoundId, StringComparison.Ordinal))
            {
                _scoreRoundId = settlement.Round.RoundId;
                _scoreFrom = null; _scoreTo = null; _scoreMotion = false;
                if (_authorityCanContinue && _navigation is ILocalLiteDisplayedScoreBridge bridge &&
                    bridge.TryTakeDisplayedScores(state.Binding.SessionId, state.Binding.RoomId,
                        _scoreRoundId, state.Binding.ScopeId, state.Generation, state.Binding.OwnerEpoch,
                        state.Binding.BindingEpoch, state.Binding.ConnectionEpoch, out var scores, out bool animate) && scores.Count == 4)
                {
                    _scoreFrom = new[] { scores[0], scores[1], scores[2], scores[3] };
                    _scoreMotion = animate;
                    if (animate) BeginSettlementEntrance();
                }
            }
            UpdateDisplay(settlement);
            RefreshClub(state,settlement.Round);
            if (_localLiteMode && settlement.Round != null &&
                !string.Equals(_lastLiteSettlementRound, settlement.Round.RoundId, StringComparison.Ordinal))
            {
                _lastLiteSettlementRound = settlement.Round.RoundId;
                LocalLiteRunContext.RecordStage(LocalLiteRunContext.CurrentCaseId, "settlement");
            }
        }

        private void UpdateDisplay(SettlementViewModel model)
        {
            var round = model.Round;
            var match = model.Match;
            var ledger = model.Ledger;
            _scoreWinner = round?.WinnerSeat ?? -1;
            Array.Clear(_scorePayers, 0, _scorePayers.Length);
            if (round != null)
                foreach (var payment in round.Payments)
                    if (payment.FromSeat >= 0 && payment.FromSeat < 4 && payment.Amount > 0)
                        _scorePayers[payment.FromSeat] = true;
            LocalLiteMatchProgress? liteMatch =
                (_navigation as ILocalLiteMatchNavigation)?.CurrentMatchProgress;
            LocalLiteRoundSettlementSummary? authorizedPaymentSummary = _localLiteMode && _authorityCanContinue
                ? liteMatch?.LastRoundSettlement ?? (_navigation as ILocalLiteRoundSettlementSource)?.LastRoundSettlement
                : null;
            bool hasWinPayments = round != null && authorizedPaymentSummary != null &&
                string.Equals(round.RoundId, authorizedPaymentSummary.RoundId, StringComparison.Ordinal) &&
                authorizedPaymentSummary.WinnerSeat >= 0 && authorizedPaymentSummary.WinnerSeat < 4 &&
                authorizedPaymentSummary.SettlementDeltas.Count == 4;
            if (hasWinPayments && round!.Payments.Count == 0)
            {
                _scoreWinner = authorizedPaymentSummary!.WinnerSeat;
                for (int seat = 0; seat < 4; seat++)
                    _scorePayers[seat] = seat != _scoreWinner && authorizedPaymentSummary.SettlementDeltas[seat] < 0;
            }
            bool matchFinished = _localLiteMode && (_matchFinished || liteMatch?.Finished == true || match.IsFinished);
            if (matchFinished && !_matchFinished)
            {
                _rankingMotion = _scoreMotion && _scoreFrom != null;
                _rankingStartedAt = Time.realtimeSinceStartupAsDouble;
                _scoreMotion = false;
                FinishSettlementEntrance();
                RenderAnimatedScores();
                _continuationEpoch++;
                _activePreparation = null;
                if (_openingDialog != null) Destroy(_openingDialog.gameObject);
                _openingDialog = null;
                _continueAt = double.PositiveInfinity;
            }
            _matchFinished = matchFinished;
            bool fourWinds = round?.DrawReason == "FOUR_WINDS";
            bool fastContinue = fourWinds && !matchFinished && liteMatch is { Finished: false };
            // An in-flight continuation is not an authority loss. Keep the
            // lifecycle epoch stable while disabling additional submissions.
            bool ready = round != null && !string.IsNullOrEmpty(round.RoundId) && !matchFinished &&
                (!_localLiteMode || _authorityCanContinue);
            if (_localLiteMode && !ready && _settlementReady)
            {
                _continuationEpoch++;
                if (_activePreparation != null && double.IsInfinity(_continueAt) && _countdownStartedAt > 0)
                    _continueAt = _countdownStartedAt + (_countdownFast ? FourWindsNoticeSeconds : AutoContinueSeconds);
                _activePreparation = null;
                if (_openingDialog != null) Destroy(_openingDialog.gameObject);
                _openingDialog = null;
            }
            _settlementReady = ready;

            if (_titleText != null)
            {
                string nextWindLabel = liteMatch?.RoundWind switch
                {
                    1 => "东",
                    2 => "南",
                    3 => "西",
                    4 => "北",
                    _ => "东"
                };
                _titleText.text = _localLiteMode
                    ? liteMatch == null ? "【单局结算】 G2 Local Lite"
                        : matchFinished ? "【整场结算】"
                        : fastContinue ? "四风连打，进入下一小局"
                        : "【本局结算】 下一局：" +
                          nextWindLabel +
                          (liteMatch.RoundNumber + 1) + "局"
                    : match.IsFinished ? "【终局对局结算】" : "【本局结算】";
            }

            _countdownTitlePrefix = _localLiteMode && !matchFinished && liteMatch is { Finished: false } && round != null
                ? (fastContinue ? "四风连打，进入下一小局" : _titleText?.text)
                : null;

            if (_localLiteMode && _restartButton != null && liteMatch != null)
            {
                bool canContinue = ready;
                _restartButton.gameObject.SetActive(canContinue);
                _restartButton.interactable = canContinue && !_restarting &&
                    !string.Equals(_pendingContinuationRoundId, round?.RoundId, StringComparison.Ordinal);
                if (_backButton != null)
                {
                    RectTransform? backRt = _backButton.GetComponent<RectTransform>();
                    if (backRt != null)
                    {
                        backRt.anchoredPosition = canContinue ? new Vector2(-150f, -325f) : new Vector2(0f, -325f);
                    }
                }
                if (matchFinished)
                {
                    _continueAt = double.PositiveInfinity;
                }
                else if (canContinue && !string.Equals(_countdownRoundId, round!.RoundId, StringComparison.Ordinal))
                {
                    _continuationEpoch++;
                    _activePreparation = null;
                    if (_openingDialog != null) Destroy(_openingDialog.gameObject);
                    _openingDialog = null;
                    _restarting = false;
                    _restartButton.interactable = true;
                    _countdownRoundId = round.RoundId;
                    if (isActiveAndEnabled && !_returningToMenu && !_restarting && _activePreparation == null)
                    {
                        _countdownStartedAt = Time.realtimeSinceStartupAsDouble;
                        _countdownFast = fastContinue;
                        _continueAt = _countdownStartedAt + (fastContinue ? FourWindsNoticeSeconds : AutoContinueSeconds);
                    }
                }
                else if (canContinue && fastContinue && !_countdownFast && !double.IsInfinity(_continueAt))
                {
                    _countdownFast = true;
                    _continueAt = _countdownStartedAt + FourWindsNoticeSeconds;
                }
            }

            RefreshCountdownTitle();

            // Round settlement
            if (round != null)
            {
                if (_roundInfoText != null)
                {
                    string tableFacts = _localLiteMode && _settlementHonba.HasValue && _settlementSticks.HasValue
                        ? $" | {_settlementHonba.Value}本场 | 供托{_settlementSticks.Value}"
                        : string.Empty;
                    _roundInfoText.text = $"局: {round.RoundId} | 结果: {round.SummaryText}{tableFacts}";
                }

                if (_winSummaryText != null)
                {
                    if (round.WinnerSeat >= 0)
                    {
                        string triggerInfo = round.LoserSeat >= 0 ? $" (放铳席位: {round.LoserSeat})" : "";
                        _winSummaryText.text = $"胜者席位: {round.WinnerSeat}{triggerInfo} | 得分: {round.Score}点 | {round.Han}番{round.Fu}符";
                    }
                    else if (!string.IsNullOrEmpty(round.DrawReason))
                    {
                        string reasonText = YakuTextMapper.GetDrawGameReasonLabel(round.DrawReason);
                        _winSummaryText.text = $"流局结算原因: {reasonText}";
                    }
                    else
                    {
                        _winSummaryText.text = "结算数据处理中...";
                    }
                }

                if (_yakuListText != null)
                {
                    bool hasLiteDora = _localLiteMode &&
                                       round.Breakdown != null &&
                                       (round.Breakdown.DoraCount > 0 ||
                                        (round.Breakdown.UraAuthorized && round.Breakdown.UraCount > 0));
                    if (round.Yaku.Count > 0 || hasLiteDora)
                    {
                        var sb = new StringBuilder("【役种列表】\n");
                        sb.AppendLine($"席位{round.WinnerSeat}:");
                        foreach (var y in round.Yaku)
                        {
                            sb.AppendLine($"  - {y.Label} ({y.Han}番)");
                        }
                        if (round.Breakdown != null && round.Breakdown.DoraCount > 0)
                        {
                            sb.AppendLine($"  - 宝牌 ({round.Breakdown.DoraCount}番)");
                        }
                        if (_localLiteMode && round.Breakdown != null && round.Breakdown.UraAuthorized && round.Breakdown.UraCount > 0)
                        {
                            sb.AppendLine($"  - 里宝牌 ({round.Breakdown.UraCount}番)");
                        }
                        _yakuListText.text = sb.ToString().TrimEnd();
                    }
                    else
                    {
                        _yakuListText.text = string.Empty;
                    }
                }

                if (_scoreBreakdownText != null)
                {
                    if (round.WinnerSeat >= 0)
                    {
                        if (_localLiteMode)
                        {
                            string winTileLabel = FormatTileLabel(round.WinTileId);
                            _scoreBreakdownText.text = $"【番符得分明细】\n席位{round.WinnerSeat}: {round.Han}番{round.Fu}符 (和牌: {winTileLabel}) -> 算分总计: {round.Score}点";
                        }
                        else
                        {
                            _scoreBreakdownText.text = $"【番符得分明细】\n席位{round.WinnerSeat}: {round.Han}番{round.Fu}符 -> 算分总计: {round.Score}点";
                        }
                    }
                    else if (_localLiteMode && !string.IsNullOrEmpty(round.DrawReason))
                    {
                        if (round.TenpaiSeats.Count > 0)
                        {
                            var sb = new StringBuilder("【流局听牌席位】\n");
                            for (int i = 0; i < round.TenpaiSeats.Count; i++)
                            {
                                if (i > 0) sb.Append(" | ");
                                sb.Append($"席位{round.TenpaiSeats[i]}");
                            }
                            _scoreBreakdownText.text = sb.ToString();
                        }
                        else
                        {
                            // The wire format has no presence bit for an empty
                            // tenpai list, so it cannot prove that nobody is ready.
                            _scoreBreakdownText.text = string.Empty;
                        }
                    }
                    else
                    {
                        _scoreBreakdownText.text = string.Empty;
                    }
                }

                LocalLiteRoundSettlementSummary? liteSummary = _localLiteMode
                    ? liteMatch?.LastRoundSettlement ?? (_navigation as ILocalLiteRoundSettlementSource)?.LastRoundSettlement
                    : null;
                bool hasMatchedLiteSummary = liteSummary != null &&
                                             !string.IsNullOrEmpty(round.RoundId) &&
                                             string.Equals(liteSummary.RoundId, round.RoundId, StringComparison.Ordinal);

                if (_paymentsText != null)
                {
                    void AppendWinSupplement(StringBuilder sb)
                    {
                        if (!hasWinPayments || authorizedPaymentSummary == null) return;
                        if (authorizedPaymentSummary.StickAward is long award && award > 0)
                            sb.AppendLine($"席位{_scoreWinner}获得供托: {award}点");
                        if (authorizedPaymentSummary.TotalDeltas.Count != 4) return;
                        sb.Append("整局点数变动: ");
                        for (int seat = 0; seat < 4; seat++)
                        {
                            if (seat != 0) sb.Append(" | ");
                            long delta = authorizedPaymentSummary.TotalDeltas[seat];
                            sb.Append($"席位{seat}: {(delta > 0 ? "+" : "")}{delta}点");
                        }
                    }
                    if (round.Payments.Count > 0)
                    {
                        var sb = new StringBuilder("【点棒收付变动】\n");
                        foreach (var p in round.Payments)
                        {
                            sb.AppendLine(p.FormatTransfer());
                        }
                        AppendWinSupplement(sb);
                        _paymentsText.text = sb.ToString().TrimEnd();
                    }
                    else if (hasWinPayments)
                    {
                        var sb = new StringBuilder("【本次和牌支付】\n");
                        for (int seat = 0; seat < 4; seat++)
                            if (_scorePayers[seat])
                                sb.AppendLine($"席位{seat} -> 席位{_scoreWinner}: {-authorizedPaymentSummary!.SettlementDeltas[seat]}点");
                        AppendWinSupplement(sb);
                        _paymentsText.text = sb.ToString().TrimEnd();
                    }
                    else if (_localLiteMode && hasMatchedLiteSummary && liteSummary!.TotalDeltas.Count == 4)
                    {
                        bool anyDelta = false;
                        for (int s = 0; s < 4; s++)
                        {
                            if (liteSummary.TotalDeltas[s] != 0)
                            {
                                anyDelta = true;
                                break;
                            }
                        }

                        if (!anyDelta)
                        {
                            _paymentsText.text = "【点棒收付变动】\n无点棒变动（各席 0点）";
                        }
                        else
                        {
                            var sb = new StringBuilder("【整局点数变动（支付明细暂无）】\n");
                            for (int s = 0; s < 4; s++)
                            {
                                if (s > 0) sb.Append(" | ");
                                long delta = liteSummary.TotalDeltas[s];
                                string signed = delta > 0 ? $"+{delta}" : delta.ToString();
                                sb.Append($"席位{s}: {signed}点");
                            }
                            _paymentsText.text = sb.ToString();
                        }
                    }
                    else if (_localLiteMode)
                    {
                        _paymentsText.text = "【点棒收付变动】\n权威点棒明细暂无";
                    }
                    else
                    {
                        _paymentsText.text = string.Empty;
                    }
                }

                if (_newScoresText != null)
                {
                    IReadOnlyList<SeatScoreItem> effectiveScores = round.NewScores;
                    if (effectiveScores.Count == 0 && _localLiteMode && hasMatchedLiteSummary && liteSummary!.FinalScores.Count == 4)
                    {
                        var fallbackScores = new List<SeatScoreItem>(4);
                        for (int s = 0; s < 4; s++)
                        {
                            fallbackScores.Add(new SeatScoreItem(s, liteSummary.FinalScores[s]));
                        }
                        effectiveScores = fallbackScores;
                    }

                    if (effectiveScores.Count > 0)
                    {
                        if (_localLiteMode && effectiveScores.Count == 4)
                        {
                            var final = new long[4];
                            var seen = new bool[4];
                            bool valid = true;
                            foreach (var item in effectiveScores)
                            {
                                if (item.Seat < 0 || item.Seat >= 4 || seen[item.Seat]) { valid = false; break; }
                                seen[item.Seat] = true; final[item.Seat] = item.Score;
                            }
                            if (valid)
                            {
                                if (_scoreTo == null)
                                {
                                    _scoreTo = final;
                                    _scoreStartedAt = Time.realtimeSinceStartupAsDouble;
                                }
                                else
                                {
                                    // Late authoritative corrections are shown immediately.
                                    for (int s = 0; s < 4; s++)
                                        if (_scoreTo[s] != final[s]) { _scoreTo = final; _scoreMotion = false; break; }
                                }
                                RenderAnimatedScores();
                            }
                            else _newScoresText.text = "【结算后点棒】: 数据暂无";
                        }
                        else
                        {
                        var sb = new StringBuilder("【结算后点棒】: ");
                        for (int i = 0; i < effectiveScores.Count; i++)
                        {
                            if (i > 0) sb.Append(" | ");
                            sb.Append($"席位{effectiveScores[i].Seat}: {effectiveScores[i].Score}点");
                        }
                        _newScoresText.text = sb.ToString();
                        }
                    }
                    else if (_localLiteMode)
                    {
                        _newScoresText.text = "【结算后点棒】: 数据暂无";
                    }
                    else
                    {
                        _newScoresText.text = string.Empty;
                    }
                }
            }
            else
            {
                if (_roundInfoText != null) _roundInfoText.text = "等待本局结算结果...";
                if (_winSummaryText != null) _winSummaryText.text = "暂无局结算数据";
                if (_yakuListText != null) _yakuListText.text = string.Empty;
                if (_scoreBreakdownText != null) _scoreBreakdownText.text = string.Empty;
                if (_paymentsText != null) _paymentsText.text = string.Empty;
                if (_newScoresText != null) _newScoresText.text = string.Empty;
            }

            // Match rankings
            if (_matchSummaryRoot != null)
            {
                _matchSummaryRoot.SetActive(matchFinished ||
                    (!_localLiteMode && (match.IsFinished || match.Rankings.Count > 0)));
            }

            if (_matchRankingsText != null)
            {
                if (liteMatch?.Finished == true)
                {
                    if (_rankingSeats == null && liteMatch.RankingSeats.Count > 0 && liteMatch.Scores.Count == 4)
                    {
                        _rankingSeats = new int[liteMatch.RankingSeats.Count];
                        for (int i = 0; i < _rankingSeats.Length; i++) _rankingSeats[i] = liteMatch.RankingSeats[i];
                        _rankingScores = new[] { liteMatch.Scores[0], liteMatch.Scores[1], liteMatch.Scores[2], liteMatch.Scores[3] };
                        _rankingReason = liteMatch.FinishReason;
                    }
                    else if (_rankingSeats != null && liteMatch.RankingSeats.Count > 0 && liteMatch.Scores.Count == 4)
                    {
                        bool changed = _rankingSeats.Length != liteMatch.RankingSeats.Count;
                        for (int i = 0; !changed && i < _rankingSeats.Length; i++)
                            changed = _rankingSeats[i] != liteMatch.RankingSeats[i];
                        for (int i = 0; !changed && i < 4; i++)
                            changed = _rankingScores![i] != liteMatch.Scores[i];
                        if (changed)
                        {
                            _rankingSeats = new int[liteMatch.RankingSeats.Count];
                            for (int i = 0; i < _rankingSeats.Length; i++) _rankingSeats[i] = liteMatch.RankingSeats[i];
                            _rankingScores = new[] { liteMatch.Scores[0], liteMatch.Scores[1], liteMatch.Scores[2], liteMatch.Scores[3] };
                            _rankingMotion = false;
                        }
                        _rankingReason = liteMatch.FinishReason;
                    }
                    var sb = new StringBuilder("【整场最终名次】\n");
                    if (!string.IsNullOrEmpty(liteMatch.FinishReason))
                        sb.AppendLine("终局原因: " + liteMatch.FinishReason);
                    for (int i = 0; i < liteMatch.RankingSeats.Count; i++)
                    {
                        int seat = liteMatch.RankingSeats[i];
                        if (seat < 0 || seat >= liteMatch.Scores.Count) continue;
                        sb.AppendLine($"{(i == 0 ? "★ " : "")}{i + 1}. 席位{seat}: {liteMatch.Scores[seat]}点");
                    }
                    _matchRankingsText.text = sb.ToString().TrimEnd();
                }
                else if (match.Rankings.Count > 0)
                {
                    var sb = new StringBuilder();
                    sb.AppendLine("【整场终局名次】");
                    for (int i = 0; i < match.Rankings.Count; i++)
                    {
                        MatchRankingItem r = match.Rankings[i];
                        string scoreStr = r.FinalScore.HasValue ? $"{r.FinalScore.Value}点" : "点数未知";
                        sb.AppendLine($"第{r.Rank}位: 席位{r.Seat} ({scoreStr})");
                    }
                    _matchRankingsText.text = sb.ToString().TrimEnd();
                }
                else
                {
                    _matchRankingsText.text = string.Empty;
                }
            }

            RenderRankingRows();

            // Private ledger
            if (_privateLedger != null)
            {
                _privateLedger.UpdateView(ledger);
            }
        }

        public void ClearDisplay()
        {
            CloseClub();
            _continuationEpoch++;
            _settlementBinding = null;
            _scoreRoundId = null; _scoreFrom = null; _scoreTo = null; _scoreMotion = false;
            FinishSettlementEntrance();
            _mergedRoundId = null; _mergedEvents.Clear(); _mergedConflict = false;
            _lastSettlementEventSequence = 0;
            _scoreDealer = -1; _scoreWinner = -1; Array.Clear(_scorePayers, 0, _scorePayers.Length);
            _settlementHonba = null; _settlementSticks = null;
            _rankingSeats = null; _rankingScores = null; _rankingReason = string.Empty; _rankingMotion = false;
            _matchFinished = false;
            _settlementReady = false;
            _authorityCanContinue = false;
            _lastControlEpoch = null;
            _pendingContinuationRoundId = null;
            if (_openingDialog != null) Destroy(_openingDialog.gameObject);
            _openingDialog = null;
            _continueAt = double.PositiveInfinity;
            _countdownRoundId = null;
            _countdownStartedAt = 0; _countdownFast = false;
            _countdownTitlePrefix = null;
            _lastLiteSettlementRound = null;
            _restarting = false;
            _returningToMenu = false;
            _activePreparation = null;
            if (_titleText != null) _titleText.text = "结算画面";
            if (_roundInfoText != null) _roundInfoText.text = string.Empty;
            if (_winSummaryText != null) _winSummaryText.text = string.Empty;
            if (_yakuListText != null) _yakuListText.text = string.Empty;
            if (_scoreBreakdownText != null) _scoreBreakdownText.text = string.Empty;
            if (_paymentsText != null) _paymentsText.text = string.Empty;
            if (_newScoresText != null) _newScoresText.text = string.Empty;
            if (_matchSummaryRoot != null) _matchSummaryRoot.SetActive(false);
            if (_matchRankingsText != null) _matchRankingsText.text = string.Empty;
            if (_incompatibleBannerRoot != null) _incompatibleBannerRoot.SetActive(false);
            if (_incompatibleBannerText != null) _incompatibleBannerText.text = string.Empty;

            if (_privateLedger != null)
            {
                _privateLedger.Clear();
            }
        }

        private void RenderAnimatedScores()
        {
            if (_newScoresText == null || _scoreTo == null) return;
            double t = _scoreMotion && _scoreFrom != null
                ? Math.Max(0, Math.Min(1, (Time.realtimeSinceStartupAsDouble - _scoreStartedAt - 0.280) / 0.360)) : 1;
            var text = new StringBuilder("【结算后点棒】: ");
            for (int seat = 0; seat < 4; seat++)
            {
                if (seat != 0) text.Append(" | ");
                long target = _scoreTo[seat];
                long start = _scoreFrom == null ? target : _scoreFrom[seat];
                long value = start == target ? target : start + (long)Math.Round((target - start) * t);
                text.Append($"席位{seat}: {value}点");
                if (_scoreFrom != null && target != start)
                    text.Append($" ({(target - start > 0 ? "+" : "")}{target - start})");
                if (seat == _scoreWinner) text.Append(" 和牌者");
                if (_scorePayers[seat]) text.Append(" 支付");
                if (_settlementBinding?.SeatId == seat) text.Append(" 本人");
                if (seat == _scoreDealer) text.Append(" 庄");
            }
            _newScoresText.text = text.ToString();
        }

        private void RenderRankingRows()
        {
            if (_matchRankingsText == null || _rankingSeats == null || _rankingScores == null || !_matchFinished) return;
            double elapsed = Time.realtimeSinceStartupAsDouble - _rankingStartedAt;
            float movement = _rankingMotion ? Mathf.Clamp01((float)((elapsed - .2) / .35)) : 1f;
            bool highlight = !_rankingMotion || elapsed >= .55;
            var text = new StringBuilder("【整场最终名次】\n");
            if (!string.IsNullOrEmpty(_rankingReason)) text.AppendLine("终局原因: " + _rankingReason);
            for (int place = 0; place < _rankingSeats.Length; place++)
            {
                int seat = _rankingSeats[place];
                if (seat < 0 || seat >= _rankingScores.Length) continue;
                float offset = (place - seat) * (1f - movement) * 1.2f;
                text.Append($"<voffset={offset.ToString("0.###", System.Globalization.CultureInfo.InvariantCulture)}em>");
                if (place == 0 && highlight) text.Append("<color=#E9C46A>★ ");
                text.Append($"{place + 1}. 席位{seat}: {_rankingScores[seat]}点");
                if (place == 0 && highlight) text.Append("</color>");
                text.AppendLine("</voffset>");
            }
            _matchRankingsText.text = text.ToString().TrimEnd();
        }

        private void BeginSettlementEntrance()
        {
            Transform? parent = _roundInfoText != null ? _roundInfoText.transform.parent : null;
            if (parent == null || parent.name != "RoundSettlementPanel" || parent is not RectTransform rect) return;
            _settlementPanel = rect;
            _settlementPanelPosition = rect.anchoredPosition;
            _settlementPanelGroup = rect.GetComponent<CanvasGroup>();
            if (_settlementPanelGroup == null) _settlementPanelGroup = rect.gameObject.AddComponent<CanvasGroup>();
            if (_paymentsText != null) _paymentsBaseAlpha = _paymentsText.alpha;
            if (rect.TryGetComponent<Image>(out var background)) background.color = new Color(.025f, .075f, .14f, .96f);
            _settlementEntranceAt = Time.realtimeSinceStartupAsDouble;
            RenderSettlementEntrance();
        }

        private void RenderSettlementEntrance()
        {
            if (_settlementPanel == null || _settlementPanelGroup == null) return;
            double elapsed = Time.realtimeSinceStartupAsDouble - _settlementEntranceAt;
            float panel = Mathf.Clamp01((float)((elapsed - .1) / .1));
            float payments = Mathf.Clamp01((float)((elapsed - .2) / .125));
            _settlementPanelGroup.alpha = panel;
            _settlementPanel.anchoredPosition = _settlementPanelPosition + new Vector2(0, -10f * (1f - panel));
            if (_paymentsText != null) _paymentsText.alpha = _paymentsBaseAlpha * payments;
            if (elapsed >= .325) FinishSettlementEntrance();
        }

        private void FinishSettlementEntrance()
        {
            if (_settlementPanel == null && _settlementPanelGroup == null) return;
            if (_settlementPanel != null) _settlementPanel.anchoredPosition = _settlementPanelPosition;
            if (_settlementPanelGroup != null) _settlementPanelGroup.alpha = 1f;
            if (_paymentsText != null) _paymentsText.alpha = _paymentsBaseAlpha;
            _settlementPanel = null; _settlementPanelGroup = null;
        }

        private static bool SameSettlementBinding(SessionBindingView a, SessionBindingView b) =>
            SameSettlementSession(a, b) && a.OwnerEpoch == b.OwnerEpoch && a.BindingEpoch == b.BindingEpoch &&
            a.ConnectionEpoch == b.ConnectionEpoch;

        private static bool SameSettlementSession(SessionBindingView a, SessionBindingView b) =>
            string.Equals(a.SessionId, b.SessionId, StringComparison.Ordinal) &&
            string.Equals(a.RoomId, b.RoomId, StringComparison.Ordinal) &&
            string.Equals(a.TableId, b.TableId, StringComparison.Ordinal) &&
            a.Role == b.Role && a.SeatId == b.SeatId &&
            string.Equals(a.ScopeId, b.ScopeId, StringComparison.Ordinal) &&
            string.Equals(a.AccountId, b.AccountId, StringComparison.Ordinal);

        public void OnBackClicked()
        {
            if (_activePreparation != null || _restarting || _returningToMenu) return;
            if (!UiInputLifecycle.Instance.ConsumeClickOrSubmit(_backButton != null ? _backButton.gameObject : null))
            {
                return;
            }
            LeaveSettlement();
        }

        private void LeaveSettlement()
        {
            if (_activePreparation != null || _restarting || _returningToMenu) return;
            Debug.Log("SETTLEMENT_BACK_CLICKED: Returning to menu...");
            if (_localLiteMode)
            {
                _continueAt = double.PositiveInfinity;
                _ = ReturnLiteToMenuAsync();
                return;
            }
            _navigation?.BackToMenu();
        }

        private async System.Threading.Tasks.Task ReturnLiteToMenuAsync()
        {
            if (_navigation is not ILocalLiteNavigation lite) return;
            _returningToMenu = true;
            try
            {
                if (!await lite.ReturnToMenuLiteAsync())
                {
                    LocalLiteRunContext.SetPublicError("LOCAL_ROOM_CLOSE_FAILED");
                    if (_titleText != null) _titleText.text = "Close failed; no new round was started";
                }
            }
            finally { _returningToMenu = false; }
        }

        private void ConfigureLiteActions()
        {
            if (_backButton == null) return;
            _restartButton = Instantiate(_backButton, _backButton.transform.parent);
            _restartButton.name = "LocalLiteRestartButton";
            EnsurePointerLifecycleTrigger(_restartButton);
            _restartButton.onClick.RemoveAllListeners();
            _restartButton.onClick.AddListener(OnRestartClicked);
            SetLiteLabel(_backButton, "返回开始", "Back to menu");
            RectTransform back = _backButton.GetComponent<RectTransform>();
            if (back != null) back.anchoredPosition = new Vector2(-150f, -325f);
            if ((_navigation as ILocalLiteMatchNavigation)?.CurrentMatchProgress != null)
                SetLiteLabel(_restartButton, "确定", "Confirm");
            else
                SetLiteLabel(_restartButton, "再开一局", "New round");
            RectTransform restart = _restartButton.GetComponent<RectTransform>();
            if (restart != null) restart.anchoredPosition = new Vector2(150f, -325f);
        }

        private static void EnsurePointerLifecycleTrigger(Button? button)
        {
            if (button != null && button.GetComponent<UiPointerLifecycleTrigger>() == null)
            {
                button.gameObject.AddComponent<UiPointerLifecycleTrigger>();
            }
        }

        private static void SetLiteLabel(Button button, string label, string fallback)
        {
            TMP_Text? source = button.GetComponentInChildren<TMP_Text>(true);
            if (source == null) return;
            source.text = label;
            source.enabled = true;
            if (Application.platform != RuntimePlatform.WindowsPlayer && Application.platform != RuntimePlatform.WindowsEditor)
                return;
            Transform? oldLabel = source.transform.Find("LocalLiteSystemFontLabel");
            if (oldLabel != null)
            {
                oldLabel.gameObject.SetActive(false);
                Destroy(oldLabel.gameObject);
            }
            int size = Mathf.Max(1, Mathf.RoundToInt(source.fontSize));
            Font? font = Mahjong.Unity.UI.FontFallbackResolver.CreateWindowsSystemFont(label, size);
            if (font == null)
            {
                source.text = fallback;
                return;
            }
            source.enabled = false;
            var labelObject = new GameObject("LocalLiteSystemFontLabel", typeof(RectTransform), typeof(UnityEngine.UI.Text));
            labelObject.transform.SetParent(source.transform, false);
            RectTransform rect = (RectTransform)labelObject.transform;
            rect.anchorMin = Vector2.zero;
            rect.anchorMax = Vector2.one;
            rect.offsetMin = Vector2.zero;
            rect.offsetMax = Vector2.zero;
            UnityEngine.UI.Text text = labelObject.GetComponent<UnityEngine.UI.Text>();
            text.font = font;
            text.fontSize = size;
            text.color = source.color;
            text.alignment = TextAnchor.MiddleCenter;
            text.raycastTarget = false;
            text.text = label;
        }

        private static void SetLabel(Button button, string label)
        {
            TMP_Text? text = button.GetComponentInChildren<TMP_Text>(true);
            if (text != null) text.text = label;
        }

        private static string FormatTileLabel(uint tileId)
        {
            if (tileId > 135) return $"?[{tileId}]";
            if (tileId == 19) return "赤5万";
            if (tileId == 55) return "赤5索";
            if (tileId == 91) return "赤5筒";

            int kind = (int)(tileId / 4);
            if (kind < 9) return $"{kind + 1}万";
            if (kind < 18) return $"{kind - 8}索";
            if (kind < 27) return $"{kind - 17}筒";
            return kind switch
            {
                27 => "东",
                28 => "南",
                29 => "西",
                30 => "北",
                31 => "白",
                32 => "发",
                33 => "中",
                _ => $"?[{tileId}]"
            };
        }

        private void OnRestartClicked()
        {
            if (!UiInputLifecycle.Instance.ConsumeClickOrSubmit(_restartButton != null ? _restartButton.gameObject : null)) return;
            BeginNextRound();
        }

        private void BeginNextRound()
        {
            if ((_navigation is ILocalLiteMatchNavigation && !_settlementReady) || _matchFinished || _restarting || _activePreparation != null || _returningToMenu ||
                (!string.IsNullOrEmpty(_pendingContinuationRoundId) &&
                 string.Equals(_pendingContinuationRoundId, _countdownRoundId, StringComparison.Ordinal)) ||
                _restartButton == null || !_restartButton.isActiveAndEnabled) return;
            if ((_navigation as ILocalLiteMatchNavigation)?.CurrentMatchProgress is { } match &&
                (match.Finished || _countdownRoundId == null)) return;
            _scoreMotion = false;
            FinishSettlementEntrance();
            RenderAnimatedScores();
            _continueAt = double.PositiveInfinity;
            if (_navigation is ILocalLitePreparationNavigation prepared && _restartButton != null)
            {
                try
                {
                    _activePreparation = prepared.BeginOpeningPreparation();
                    ILocalLiteOpeningPreparation choice = _activePreparation;
                    long epoch = _continuationEpoch;
                    string? roundId = _countdownRoundId;
                    _openingDialog = LocalLiteOpeningPreparationDialog.Show(_restartButton, choice, () =>
                    {
                        if (!isActiveAndEnabled || epoch != _continuationEpoch || _matchFinished ||
                            !ReferenceEquals(_activePreparation, choice) ||
                            !string.Equals(roundId, _countdownRoundId, StringComparison.Ordinal) ||
                            (_navigation as ILocalLiteMatchNavigation)?.CurrentMatchProgress is { Finished: true }) return;
                        _activePreparation = null;
                        _openingDialog = null;
                        _ = RestartLiteAsync(choice);
                    });
                }
                catch (Exception ex)
                {
                    _activePreparation = null;
                    if (_titleText != null) _titleText.text = "Opening preparation failed";
                    Debug.LogWarning("OPENING_PREPARATION_FAILED: " + ex.GetType().Name);
                }
                return;
            }
            _ = RestartLiteAsync(null);
        }

        private async System.Threading.Tasks.Task RestartLiteAsync(ILocalLiteOpeningPreparation? preparation)
        {
            if (_navigation is not ILocalLiteNavigation lite) return;
            long epoch = _continuationEpoch;
            _pendingContinuationRoundId = _countdownRoundId;
            _restarting = true;
            if (_restartButton != null) _restartButton.interactable = false;
            if (_titleText != null) _titleText.text = "Closing old round and starting new...";
            try
            {
                LocalGameStartResult result = preparation != null &&
                                              lite is ILocalLiteMatchNavigation matchNavigation &&
                                              matchNavigation.CurrentMatchProgress != null
                    ? await matchNavigation.ContinuePreparedLocalMatchAsync(preparation)
                    : preparation != null && lite is ILocalLitePreparationNavigation prepared
                        ? await prepared.RestartPreparedLocalGameAsync(preparation)
                        : await lite.RestartLocalGameAsync();
                if (!isActiveAndEnabled || epoch != _continuationEpoch) return;
                if (result.Status == LocalGameStartStatus.Started) return;
                if (result.DefinitelyNotStarted || lite is not ILocalLiteMatchNavigation)
                    _pendingContinuationRoundId = null;
                if (result.Status != LocalGameStartStatus.Started) LocalLiteRunContext.SetPublicError(result.StableErrorCode ?? result.Status.ToString());
                if (_titleText != null) _titleText.text = result.IsTerminal
                    ? "Close failed; new round was not started"
                    : "Restart failed: " + (result.StableErrorCode ?? result.Status.ToString());
            }
            catch (Exception ex)
            {
                if (!isActiveAndEnabled || epoch != _continuationEpoch) return;
                if (_titleText != null) _titleText.text = "Restart failed: LOCAL_GAME_START_FAILED";
                Debug.LogWarning("LOCAL_LITE_RESTART_FAILED: LOCAL_GAME_START_FAILED " + ex.GetType().Name);
            }
            finally
            {
                if (epoch == _continuationEpoch)
                {
                    _restarting = false;
                    if (_restartButton != null)
                        _restartButton.interactable = string.IsNullOrEmpty(_pendingContinuationRoundId);
                }
            }
        }
    }
}
