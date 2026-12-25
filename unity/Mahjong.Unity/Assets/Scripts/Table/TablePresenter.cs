#nullable enable
using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using TMPro;
using PlateKind = Mahjong.Unity.Table.V3CommandPlate.Kind;
using UnityEngine;
using UnityEngine.UI;
using UnityEngine.EventSystems;
using UnityEngine.InputSystem;
using Mahjong.Client;
using Mahjong.Contracts;
using Mahjong.Contracts.Wire;
using Mahjong.Unity.UI;
using Mahjong.Unity.UI.Prototype;
using Mahjong.Unity.UI.Session;

namespace Mahjong.Unity.Table
{
    /// <summary>
    /// Consolidated table presenter for Japanese Riichi Mahjong in Unity.
    /// Manages four-seat rendering, player hand/discard/meld interactions,
    /// three cheat disciplines (TileMark, SleeveBloom, BeamSwap), shuffle preparation,
    /// turn timer countdown, and confirmed animation dequeue.
    /// </summary>
    public sealed class TablePresenter : MonoBehaviour
    {
        [Header("Status & Session Info")]
        [SerializeField] private TextMeshProUGUI? _sessionInfoText;
        [SerializeField] private TextMeshProUGUI? _turnCountdownText;
        [SerializeField] private TextMeshProUGUI? _roundStatusText;
        [SerializeField] private TextMeshProUGUI? _wallRemainingText;
        [SerializeField] private TextMeshProUGUI? _doraIndicatorsText;
        [SerializeField] private TextMeshProUGUI? _lastDiscardText;
        [SerializeField] private GameObject? _pauseIndicator;
        [SerializeField] private TextMeshProUGUI? _statusBannerText;
        [SerializeField] private TextMeshProUGUI? _animationBannerText;

        [Header("Seats")]
        [SerializeField] private TableSeatView[] _seatViews = Array.Empty<TableSeatView>();

        [Header("Navigation & Controls")]
        [SerializeField] private Button? _backButton;
        [SerializeField] private Button? _viewSettlementButton;
        [SerializeField] private Button? _nextRoundButton;
        [SerializeField] private Button? _claimControlButton;
        [SerializeField] private Button? _releaseControlButton;
        [SerializeField] private TextMeshProUGUI? _controlStatusText;

        [Header("Own Hand Panel")]
        [SerializeField] private GameObject? _ownHandPanelRoot;
        [SerializeField] private Button[] _handTileButtons = Array.Empty<Button>();
        [SerializeField] private TextMeshProUGUI[] _handTileTexts = Array.Empty<TextMeshProUGUI>();
        [SerializeField] private GameObject[] _handTileMarkBadges = Array.Empty<GameObject>();
        [SerializeField] private Button? _drawnTileButton;
        [SerializeField] private TextMeshProUGUI? _drawnTileText;
        [SerializeField] private GameObject? _drawnTileMarkBadge;
        private Button? _handSortButton;
        private Button? _uiModeToggleButton;
        private V3TableView? _v3TableView;
        private V3TableResources? _v3Resources;
        private bool _localLitePresentationRequested;
        private bool _v3OriginalGeometryCaptured;
        private Vector2 _origSessionPos, _origSessionSize;
        private Vector4 _origSessionAnchors;
        private Vector2 _origCountdownPos, _origCountdownSize;
        private Vector2 _origDoraPos, _origDoraSize;
        private Vector2 _origLastDiscardPos, _origLastDiscardSize;
        private Vector2 _origControlStatusPos, _origControlStatusSize;
        private Vector4 _origControlStatusAnchors, _origReleaseControlAnchors, _origClaimControlAnchors;
        private Vector2 _origReleaseControlPos, _origReleaseControlSize, _origClaimControlPos, _origClaimControlSize;
        private Vector2 _origCheatPanelPos, _origCheatPanelSize;
        private Vector2 _origCheatPointsPos, _origCheatPointsSize;
        private Vector2 _origTileMarkPos, _origTileMarkSize;
        private Vector2 _origSleeveBloomPos, _origSleeveBloomSize;
        private Vector2 _origBeamSwapPos, _origBeamSwapSize;
        private Vector2 _origTileMarkDialogPos, _origTileMarkDialogSize;
        private Color _origTileMarkDialogColor;
        private bool _origTileMarkDialogColorCaptured;
        private Vector2 _origTileMarkStatusPos, _origTileMarkStatusSize;
        private Vector2 _origConfirmTileMarkPos, _origConfirmTileMarkSize;
        private Vector2 _origCancelTileMarkPos, _origCancelTileMarkSize;
        private Vector2 _origSleeveBloomDialogPos, _origSleeveBloomDialogSize;
        private Color _origSleeveBloomDialogColor;
        private bool _origSleeveBloomDialogColorCaptured;
        private Vector2 _origSleeveStatusPos, _origSleeveStatusSize;
        private Vector2 _origSleeveDisplayPos, _origSleeveDisplaySize;
        private Vector2 _origSleeveStorePos, _origSleeveStoreSize;
        private Vector2 _origSleeveSwapPos, _origSleeveSwapSize;
        private Vector2 _origSleevePassPos, _origSleevePassSize;
        private Vector2 _origCancelSleevePos, _origCancelSleeveSize;
        private Vector2 _origSleeveThirdPos, _origSleeveThirdSize;
        private readonly Button?[] _v3SleevePreviewButtons = new Button?[3];
        private string _sleeveRevealKey = string.Empty;
        private float _sleeveRevealStart = -1f;
        private bool _allowSleeveReveal;
        private readonly Image?[] _v3SleevePreviewBg = new Image?[3];
        private readonly Image?[] _v3SleevePreviewFaces = new Image?[3];
        private readonly TextMeshProUGUI?[] _v3SleevePreviewBadges = new TextMeshProUGUI?[3];
        private string? _submittedSleeveRequestId;
        private string? _submittedSleeveOfferId;
        private string? _submittedSleeveRoundId;
        private long _submittedSleeveGeneration;
        private string? _submittedSleeveScopeId;
        private string? _submittedSleeveWindowId;
        private uint _submittedSleeveCreatedTurnNumber;
        private readonly V3OpponentMarkSlotTracker _v3OpponentSlotTracker = new V3OpponentMarkSlotTracker();
        private Vector2 _origActionPanelPos, _origActionPanelSize;
        private readonly List<(Button? Btn, Vector2 Pos, Vector2 Size)> _origActionButtonRects = new List<(Button?, Vector2, Vector2)>(9);
        private bool _origActionPanelRaycastTarget = true;
        private Vector2 _origStatusBannerPos, _origStatusBannerSize;
        private Vector2 _origAnimationBannerPos, _origAnimationBannerSize;
        private Vector2 _origHandSortPos = new Vector2(535f, -290f);
        private Vector2 _origHandSortSize = new Vector2(100f, 54f);
        private Image? _canvasBackgroundImage;
        private Color _origCanvasBackgroundColor;
        private Color _origActionPanelColor;
        private bool _origActionPanelColorCaptured;
        private Color _origCandidatePanelColor;
        private bool _origCandidatePanelColorCaptured;
        private Vector2 _origCandidatePanelPos, _origCandidatePanelSize;
        private Vector2 _origCancelCandidatePos, _origCancelCandidateSize;
        private Vector2 _origViewSettlementPos, _origViewSettlementSize;
        private Vector4 _origViewSettlementAnchors;
        private readonly List<(Button? Btn, Color Color)> _origActionButtonColors = new List<(Button?, Color)>(10);
        private readonly List<(Button? Btn, Vector2 Pos, Vector2 Size, Color Color)> _origCandidateButtonRects = new List<(Button?, Vector2, Vector2, Color)>(8);
        private Button? _specialActionButton;
        private GameObject? _v3CandidateBlocker;
        private Button? _v3CandidatePrevButton;
        private Button? _v3CandidateNextButton;
        private int _candidatePageIndex;
        private int _candidatePageStartIndex;
        private readonly HashSet<string> _candidateDuplicateSignatures = new HashSet<string>(StringComparer.Ordinal);
        private bool _riichiDeclarationMode;
        private readonly List<uint> _displayedClosedTiles = new List<uint>();
        private readonly bool?[] _publicSeatSplitDrawHints = new bool?[4];
        private int _v3LatestDiscardSeat = -1;
        private uint? _v3LatestDiscardTile;
        private readonly Dictionary<Button, float> _responseFadeStarts = new Dictionary<Button, float>();
        private readonly List<Button> _responseFadeFinished = new List<Button>();
        private readonly List<(GameObject Ghost, float Started)> _responseFadeGhosts = new List<(GameObject, float)>();
        private bool _responseFadeAllowed;
        private bool _responseWasWindow;
        private bool _autoSortHand = true;
        private const string AutoSortHandPreferenceKey = "LocalLite.AutoSortHand";
        private string? _renderedDecisionExpiredDecisionId;
        private int _armedV3SlotIndex = -1;
        private uint _armedV3SlotTileId;
        private string? _armedV3RoundId;
        private string? _armedV3DecisionId;
        private ulong? _armedV3ControlEpoch;
        private bool _armedV3TileMarkOpen;
        private bool _armedV3BeamSwapOpen;
        private string _armedV3BeamBinding = string.Empty;

        [Header("Action Candidates")]
        [SerializeField] private GameObject? _actionPanelRoot;
        [SerializeField] private Button? _discardButton;
        [SerializeField] private Button? _chiButton;
        [SerializeField] private Button? _ponButton;
        [SerializeField] private Button? _kanButton;
        [SerializeField] private Button? _riichiButton;
        [SerializeField] private Button? _tsumoButton;
        [SerializeField] private Button? _ronButton;
        [SerializeField] private Button? _passButton;
        [SerializeField] private Button? _cancelSelectionButton;

        [Header("Candidate Option Sub-panel")]
        [SerializeField] private GameObject? _candidateSelectionPanel;
        [SerializeField] private Button[] _candidateOptionButtons = Array.Empty<Button>();
        [SerializeField] private TextMeshProUGUI[] _candidateOptionTexts = Array.Empty<TextMeshProUGUI>();
        [SerializeField] private Button? _cancelCandidateOptionButton;

        [Header("Cheat Panel")]
        [SerializeField] private GameObject? _cheatPanelRoot;
        [SerializeField] private TextMeshProUGUI? _cheatPointsText;
        [SerializeField] private Button? _tileMarkButton;
        [SerializeField] private Button? _sleeveBloomButton;
        [SerializeField] private Button? _beamSwapButton;
        [SerializeField] private Button? _preparationButton;

        [Header("TileMark Sub-dialog")]
        [SerializeField] private GameObject? _tileMarkDialog;
        [SerializeField] private TextMeshProUGUI? _tileMarkStatusText;
        [SerializeField] private Button? _confirmTileMarkButton;
        [SerializeField] private Button? _cancelTileMarkButton;

        [Header("SleeveBloom Sub-dialog")]
        [SerializeField] private GameObject? _sleeveBloomDialog;
        [SerializeField] private TextMeshProUGUI? _sleeveBloomStatusText;
        [SerializeField] private TextMeshProUGUI? _sleeveTileDisplayText;
        [SerializeField] private Button? _sleeveStoreButton;
        [SerializeField] private Button? _sleeveSwapButton;
        [SerializeField] private Button? _sleevePassButton;
        [SerializeField] private Button? _cancelSleeveButton;
        private Button? _sleeveThirdButton;

        [Header("BeamSwap Sub-dialog")]
        [SerializeField] private GameObject? _beamSwapDialog;
        [SerializeField] private TextMeshProUGUI? _beamSwapStatusText;
        [SerializeField] private Button[] _beamSlotButtons = Array.Empty<Button>();
        [SerializeField] private TextMeshProUGUI[] _beamSlotTexts = Array.Empty<TextMeshProUGUI>();
        [SerializeField] private Button? _confirmBeamSwapButton;
        [SerializeField] private Button? _keepBeamOriginalButton;
        [SerializeField] private Button? _cancelBeamButton;

        [Header("Preparation Sub-dialog")]
        [SerializeField] private GameObject? _preparationDialog;
        [SerializeField] private TextMeshProUGUI? _preparationInfoText;
        [SerializeField] private Button? _seeThroughButton;
        [SerializeField] private TextMeshProUGUI? _seeThroughButtonText;
        [SerializeField] private Button? _confirmPreparationButton;
        [SerializeField] private Button? _cancelPreparationButton;

        // Model & Interaction Pipeline
        private readonly ITableClientClock _clientClock;
        private readonly PlayerTableProjectionMapper _projectionMapper;
        private readonly TableCommandIntentFactory _intentFactory;
        private readonly TableInteractionState _interactionState;
        private readonly ConfirmedAnimationQueue _animationQueue;

        public TablePresenter()
        {
            _clientClock = new Mahjong.Client.SystemTableClientClock();
            _projectionMapper = new PlayerTableProjectionMapper(_clientClock);
            _intentFactory = new TableCommandIntentFactory(_clientClock);
            _interactionState = new TableInteractionState(_intentFactory);
            _animationQueue = new ConfirmedAnimationQueue();
        }

        private ITableCommandSink? _commandSink;
        private IAppNavigation? _navigation;
        private ISessionView? _sessionView;
        private V3OpeningGrant? _openingGrant;
        private V3OpeningGrant? _activeOpeningGrant;
        private V3OpeningGrant? _revokedOpeningGrant;
        public int OpeningGrantEvaluations { get; private set; }
        private Action? _onViewSettlement;
        private PlayerTableViewState? _latestView;
        private SessionViewState? _latestSessionView;
        private ClientVisibleEventMapping? _lastVisibleEventMapping;

        // Lifecycle fence: a pause/focus loss detaches the confirmed view feed,
        // clears pending and displayed animation, and lets a resume re-render
        // as a non-animating baseline. Late callbacks captured before the
        // boundary therefore cannot revive old private content.
        private bool _pausedForAnimations;
        private bool _focusLostForAnimations;
        private bool _sessionViewDetachedForLifecycle;
        private bool _forceAnimationBaseline;
        private bool _hasLifecycleAcceptedFence;
        private long _lifecycleAcceptedFence;
        private string _lifecycleFenceSessionId = string.Empty;
        private ISessionView? _lifecycleFenceSource;
        private long _latestViewAcceptanceSequence;

        // Selection buffers
        private readonly List<uint> _tileMarkSelectedTiles = new List<uint>();
        private sealed class MarkMotionReceipt
        {
            public string Request = string.Empty;
            public PlayerTableIdentity Identity = null!;
            public ulong ControlEpoch;
            public readonly HashSet<uint> Tiles = new HashSet<uint>();
            public readonly HashSet<string> PreviousGroups = new HashSet<string>(StringComparer.Ordinal);
            public ulong? CommandVersion;
            public ulong? EventSeq;
        }
        private MarkMotionReceipt? _markMotionReceipt;
        private sealed class CheatFeeReceipt
        {
            public string Request = string.Empty;
            public CommandKind Kind;
            public PlayerTableIdentity Identity = null!;
            public ulong ControlEpoch;
            public long Balance;
            public readonly HashSet<string> EntryIds = new HashSet<string>(StringComparer.Ordinal);
            public ulong? CommandVersion;
            public ulong? EventSeq;
        }
        private CheatFeeReceipt? _cheatFeeReceipt;
        private sealed class BeamMotionReceipt
        {
            public string Request = string.Empty;
            public PlayerTableIdentity Identity = null!;
            public ulong ControlEpoch;
            public string OfferId = string.Empty;
            public string CandidateId = string.Empty;
            public PlayerBeamSwapSlotKind SlotKind;
            public uint SlotIndex;
            public uint Outgoing;
            public uint? VisibleIncoming;
            public uint? Drawn;
            public uint[] Before = Array.Empty<uint>();
            public V3MotionPose[] BeforePoses = Array.Empty<V3MotionPose>();
            public bool[] BeforeMarked = Array.Empty<bool>();
            public bool[] BeforeDisabled = Array.Empty<bool>();
            public bool Sorted;
            public Rect ViewRect;
            public float HandScale;
            public Vector2 HandOffset;
            public V3MotionPose WallPose;
            public V3MotionPose HandPose;
            public bool Marked;
            public ulong? CommandVersion;
            public ulong? EventSeq;
            public long Deadline = long.MaxValue;
        }
        private BeamMotionReceipt? _beamMotionReceipt;
        private sealed class SleeveMotionReceipt
        {
            public string Request = string.Empty;
            public PlayerTableIdentity Identity = null!;
            public ulong ControlEpoch;
            public string OfferId = string.Empty;
            public uint Turn;
            public PlayerSleeveBloomDrawKind DrawKind;
            public uint Selected;
            public uint? PreviousDrawn;
            public uint[] Closed = Array.Empty<uint>();
            public V3MotionPose Source;
            public Rect ViewRect;
            public float HandScale;
            public Vector2 HandOffset;
            public bool Sorted;
            public ulong? CommandVersion;
            public ulong? EventSeq;
            public long Deadline = long.MaxValue;
        }
        private SleeveMotionReceipt? _sleeveMotionReceipt;
        private int _sleeveMotionDiagnostic;
        private int _beamMotionDiagnostic;
        private float _cheatFeeFlashUntil;
        private Color _cheatFeePreviousColor;
        private uint? _selectedBeamHandTile;
        private PlayerBeamSwapCandidateState? _selectedBeamCandidate;
        private bool _seeThrough;
        private string? _currentSleeveOfferId;
        private bool _sleeveBeforeDraw;
        private string? _currentBeamOfferId;
        private string? _v3OpenedBeamOfferId;
        private float _nextLocalWallRefresh;
        private string _v3BeamBindingKey = string.Empty;
        private bool _v3BeamActive;
        private bool _wallTextSuppressed;
        private bool _wallStatusWasEnabled, _wallAnimationWasEnabled, _wallDiscardWasEnabled;
        private bool _wallDoraWasEnabled, _wallSessionWasEnabled, _wallControlTextWasEnabled;
        private bool _wallUiToggleWasActive, _wallBackWasActive, _wallReleaseWasActive, _wallClaimWasActive;
        private Vector2 _wallCountdownSavedPos, _wallCountdownSavedSize;
        private bool _wallCountdownMoved;
        public bool WallStatusOverlaysSuppressed => _wallTextSuppressed &&
            _statusBannerText != null && !_statusBannerText.enabled && _animationBannerText != null && !_animationBannerText.enabled &&
            _lastDiscardText != null && !_lastDiscardText.enabled && _turnCountdownText != null && _turnCountdownText.enabled &&
            _turnCountdownText.gameObject.activeInHierarchy;

        private bool IsBeamChoiceOpen => IsV3TableActive ? _v3BeamActive : _beamSwapDialog != null && _beamSwapDialog.activeSelf;

        private bool CanUseV3Beam(PlayerTableViewState? view, string? expectedOffer = null) =>
            IsV3TableActive && BeamSwapPresentationPolicy.IsUsable(view, _clientClock.MonotonicMilliseconds,
                AnimationsSuspended || _sessionViewDetachedForLifecycle || UiInputLifecycle.Instance.IsPaused ||
                !UiInputLifecycle.Instance.AcceptingInput || HasPendingControl(), _interactionState.Pending != null, expectedOffer) &&
            (!_v3BeamActive || (view != null && string.Equals(_v3BeamBindingKey, BeamSwapPresentationPolicy.BindingKey(view), StringComparison.Ordinal)));

        // Context tracking for decision & cheat invalidation
        private string? _lastRoundId;
        private string? _lastDecisionId;
        private uint? _lastLiteClickedTile;
        private string? _lastLiteClickDecisionId;
        private float _lastLiteClickAt;
        private ulong? _lastControlEpoch;
        private ulong? _lastOwnerEpoch;
        private string? _tileMarkSelectionRoundId;
        private string? _tileMarkSelectionDecisionId;
        private ulong? _tileMarkSelectionEpoch;
        private string? _lastDisplayedSkipReason;

        // Candidate options buffer
        private readonly List<PlayerLegalActionState> _presentedActionOptions = new List<PlayerLegalActionState>();

        // Animation dequeue pacing
        private float _animationBannerTimer;
        private const float AnimationDisplayDuration = 1.0f;
        private string? _automaticSettlementRoundId;

        public PlayerTableViewState? LatestView => _latestView;
        public TableInteractionState InteractionState => _interactionState;
        public ConfirmedAnimationQueue AnimationQueue => _animationQueue;
        public V3TableView? V3TableView => _v3TableView;
        public Button? UiModeToggleButton => _uiModeToggleButton;
        public event Action<TableCommandIntent>? IntentSubmitted;

        public void ClearSmokeFocusSuspensionForInputOverride()
        {
            if (_focusLostForAnimations)
            {
                OnApplicationFocus(true);
            }
        }
        public bool IsV3TableActive =>
            (LocalLiteRunContext.Enabled || _localLitePresentationRequested) &&
            !LocalLiteRunContext.UseLegacyTableUi &&
            _v3TableView != null &&
            _v3TableView.gameObject.activeSelf;

        /// <summary>
        /// Last successfully mapped typed batch for diagnostics and directed
        /// tests. Null when the last accepted update used the legacy snapshot
        /// difference path or a baseline.
        /// </summary>
        public ClientVisibleEventMapping? LastVisibleEventMapping => _lastVisibleEventMapping;

        private void Start()
        {
            if (LocalLiteRunContext.Enabled && Application.platform == RuntimePlatform.WindowsPlayer)
                _autoSortHand = PlayerPrefs.GetInt(AutoSortHandPreferenceKey, 1) != 0;
            if (LocalLiteRunContext.Enabled)
            {
                string[] cliArgs = Environment.GetCommandLineArgs();
                if (Array.IndexOf(cliArgs, "--legacy-table-ui") >= 0)
                {
                    LocalLiteRunContext.UseLegacyTableUi = true;
                }
                LocalLiteRunContext.ApplyCliMotionModeOnce(cliArgs);
            }
            WireButtons();
            WireControlButtons();
            EnsureHandSortButton();
            if (LocalLiteRunContext.Enabled || _localLitePresentationRequested)
            {
                EnsureLocalLiteV3Setup();
            }
            if (_latestView != null)
            {
                RenderView(_latestView);
            }
            else
            {
                ResetAllViews();
            }
        }

        private void Update()
        {
            if (CanUseV3Beam(_latestView) && _latestView?.Own?.Cheat?.BeamSwap != null &&
                _latestView.Own.LocalWallPositions == null && Time.unscaledTime >= _nextLocalWallRefresh &&
                !AnimationsSuspended && _sessionView is ILocalWallPositionRefresh localRefresh)
            {
                _nextLocalWallRefresh = Time.unscaledTime + .25f;
                localRefresh.TryRefreshLocalWallPositions();
            }
            if (IsV3TableActive && Keyboard.current != null && Keyboard.current.wKey.wasPressedThisFrame &&
                !(EventSystem.current != null && EventSystem.current.currentSelectedGameObject != null &&
                  EventSystem.current.currentSelectedGameObject.GetComponent<TMP_InputField>() != null))
                TryToggleV3Wall();
            if (IsV3TableActive && _v3TableView != null && Keyboard.current != null &&
                !(EventSystem.current != null && EventSystem.current.currentSelectedGameObject != null &&
                  EventSystem.current.currentSelectedGameObject.GetComponent<TMP_InputField>() != null))
            {
                if (Keyboard.current.mKey.wasPressedThisFrame)
                {
                    V3MotionMode mode = (V3MotionMode)(((int)_v3TableView.MotionMode + 1) % 3);
                    _v3TableView.SetMotionMode(mode);
                    if (LocalLiteRunContext.Enabled)
                    {
                        LocalLiteRunContext.MotionMode = mode;
                        LocalLiteRunContext.MarkMotionModeOverridden();
                    }
                    if (_latestView != null) SyncDisplayedScoreBridge(_latestView);
                    ClearCheatFeeFlash();
                    UpdateStatusText(mode == V3MotionMode.Normal ? "动画：正常" : mode == V3MotionMode.Reduced ? "动画：减少动态" : "动画：关闭");
                }
                if (Keyboard.current.fKey.wasPressedThisFrame) { _v3TableView.FastForwardMotion(); _v3TableView.CancelDeclarations(); _v3TableView.FinishMarkAnimation(); ClearCheatFeeFlash(); }
            }
            if (UiInputLifecycle.Instance.IsPaused || !UiInputLifecycle.Instance.AcceptingInput)
            {
                if (_interactionState.Selection.HasSelection)
                {
                    _interactionState.OnPause(true);
                    if (_discardButton != null) _discardButton.interactable = false;
                    if (_tsumoButton != null) _tsumoButton.interactable = false;
                    if (_riichiButton != null) _riichiButton.interactable = false;
                    if (_latestView != null) RenderOwnHand(_latestView);
                }
            }

            UpdateCountdown();
            if (_activeOpeningGrant != null && (_v3TableView?.OpeningActive != true || !_activeOpeningGrant.IsStillValid))
            {
                if (!_activeOpeningGrant.IsStillValid)
                {
                    _revokedOpeningGrant = _activeOpeningGrant;
                    _v3TableView?.FastForwardMotion();
                    var current = _latestView;
                    var old = _activeOpeningGrant.Binding;
                    bool belongsToOldBinding = current == null ||
                        (current.Identity.Generation == _activeOpeningGrant.Generation &&
                         current.Identity.SessionId == old.SessionId && current.Identity.RoomId == old.RoomId &&
                         current.Identity.ScopeId == old.ScopeId && current.Identity.ConnectionEpoch == old.ConnectionEpoch &&
                         current.Identity.BindingEpoch == old.BindingEpoch && current.Identity.OwnerEpoch == old.OwnerEpoch &&
                         (current.Own?.Control == null || current.Own.Control.ControlEpoch <= _activeOpeningGrant.ControlEpoch));
                    if (belongsToOldBinding)
                    {
                        ScrubPrivateDisplay();
                        _latestView = null; _latestSessionView = null;
                        _interactionState.ClearSelection();
                        _forceAnimationBaseline = true;
                    }
                }
                _activeOpeningGrant = null;
            }
            if (_sleeveMotionReceipt != null && _clientClock.MonotonicMilliseconds >= _sleeveMotionReceipt.Deadline) _sleeveMotionReceipt = null;
            if (_beamMotionReceipt != null && _clientClock.MonotonicMilliseconds >= _beamMotionReceipt.Deadline)
            { _beamMotionReceipt = null; _v3TableView?.CloseWall(); }
            UpdateSleeveReveal();
            if (_cheatFeeFlashUntil > 0f && Time.realtimeSinceStartup >= _cheatFeeFlashUntil) ClearCheatFeeFlash();
            UpdateResponseFades();
            CheckDecisionExpirationTransition();
            UpdateCheatOfferExpirations();
            UpdateAnimationBanner();
            TryOpenLocalSettlement();
        }

        public bool TryHandleV3Back()
        {
            if (!IsV3TableActive) return false;
            if (_candidateSelectionPanel != null && _candidateSelectionPanel.activeInHierarchy)
            {
                CloseCandidateSelectionPanel();
                return true;
            }
            if (_v3TableView != null && _v3TableView.IsWallOpen)
            {
                _v3TableView.CloseWall();
                return true;
            }
            if (_v3TableView != null && _v3TableView.IsOpponentBubbleOpen)
            {
                _v3TableView.CloseOpponentBubble();
                return true;
            }
            if (_v3BeamActive)
            {
                _selectedBeamHandTile = null;
                _selectedBeamCandidate = null;
                _v3BeamActive = false;
                _interactionState.ClearSelection();
                _v3TableView?.SetWallOfferStatus(false, string.Empty, false, false);
                if (_latestView != null) RenderOwnHand(_latestView);
                return true;
            }
            return false;
        }

        private bool IsCurrentDecisionExpired(PlayerTableViewState? view)
        {
            var decision = view?.Own?.Decision;
            return decision?.Countdown != null &&
                   decision.Countdown.IsExpired(_clientClock.MonotonicMilliseconds);
        }

        private void CheckDecisionExpirationTransition()
        {
            var view = _latestView;
            var decision = view?.Own?.Decision;
            if (view == null || decision == null)
            {
                _renderedDecisionExpiredDecisionId = null;
                return;
            }

            if (!IsCurrentDecisionExpired(view))
            {
                if (!string.Equals(_renderedDecisionExpiredDecisionId, decision.DecisionId, StringComparison.Ordinal))
                {
                    _renderedDecisionExpiredDecisionId = null;
                }
                return;
            }

            if (string.Equals(_renderedDecisionExpiredDecisionId, decision.DecisionId, StringComparison.Ordinal))
            {
                return;
            }

            _renderedDecisionExpiredDecisionId = decision.DecisionId;
            _riichiDeclarationMode = false;
            CloseCandidateSelectionPanel();
            _interactionState.ClearSelection();
            ResetLiteDoubleClick();
            ClearArmedV3Slot();
            if (_tileMarkDialog != null && _tileMarkDialog.activeSelf)
            {
                CloseTileMarkDialog();
            }
            RenderOwnHand(view);
            RenderActionButtons(view);
            RenderCheats(view);
            UpdateStatusText("本回合决策已超时");
        }

        private void TryOpenLocalSettlement()
        {
            if (!LocalLiteRunContext.Enabled || _navigation is not ILocalLiteMatchNavigation match ||
                _latestView is not { } view || view.Board.Phase is not (PlayerGamePhase.RoundEnd or PlayerGamePhase.MatchEnd))
                return;

            string roundId = view.Board.SettlementRoundId;
            if (string.IsNullOrEmpty(roundId)) return;
            (_navigation as ILocalLiteSettlementReconciliation)?.ReconcilePendingSettlement(roundId, view.Identity.StateVersion);
            if (string.Equals(roundId, _automaticSettlementRoundId, StringComparison.Ordinal))
            {
                return;
            }

            if (match.TryOpenLocalMatchSettlement(roundId))
            {
                _automaticSettlementRoundId = roundId;
                UpdateStatusText("本局已结束，正在打开结算");
            }
        }

        private bool AnimationsSuspended => _pausedForAnimations || _focusLostForAnimations;

        private void UpdateCheatOfferExpirations()
        {
            if (IsV3TableActive)
            {
                bool usable = _v3BeamActive && CanUseV3Beam(_latestView, _currentBeamOfferId);
                if (_v3BeamActive && !usable)
                {
                    _v3BeamActive = false;
                    _selectedBeamHandTile = null;
                    _selectedBeamCandidate = null;
                    _v3TableView?.SetWallOfferStatus(false, string.Empty, false, false);
                    if (_latestView != null) SyncV3TableState(_latestView);
                }
                if (usable) UpdateBeamSwapStatus();
            }
            if (_latestView?.Own?.Cheat == null) return;

            var cheat = _latestView.Own.Cheat;
            long now = _clientClock.MonotonicMilliseconds;

            if (_sleeveBloomDialog != null && _sleeveBloomDialog.activeInHierarchy)
            {
                var sleeve = cheat.ImmediateSleeveBloom ?? cheat.OffTurnSleeveBloom;
                if (sleeve != null && sleeve.HasDeadline && (sleeve.Countdown == null || sleeve.Countdown.IsExpired(now)))
                {
                    CloseSleeveBloomDialog();
                    _currentSleeveOfferId = null;
                }
            }

            if (_beamSwapDialog != null && _beamSwapDialog.activeInHierarchy)
            {
                var beam = cheat.BeamSwap;
                if (beam != null && beam.HasDeadline && (beam.Countdown == null || beam.Countdown.IsExpired(now)))
                {
                    _v3TableView?.CloseWall();
                    _selectedBeamHandTile = null;
                    _selectedBeamCandidate = null;
                    CloseBeamSwapDialog();
                    _currentBeamOfferId = null;
                }
            }
        }

        public void ConfigureLocalLitePresentation(bool enabled)
        {
            _localLitePresentationRequested = enabled;
            if (enabled)
            {
                EnsureHandSortButton();
                EnsureLocalLiteV3Setup();
            }
            else
            {
                ApplyTableUiMode();
            }
        }

        public void SetUseV3Table(bool useV3)
        {
            bool changing = LocalLiteRunContext.UseLegacyTableUi == useV3;
            if (changing)
            {
                _v3BeamActive = false;
                _v3OpenedBeamOfferId = null;
                _currentBeamOfferId = null;
                _selectedBeamHandTile = null;
                _selectedBeamCandidate = null;
                _v3TableView?.CloseWall();
                _v3TableView?.SetWallOfferStatus(false, string.Empty, false, false);
                if (_beamSwapDialog != null) _beamSwapDialog.SetActive(false);
            }
            LocalLiteRunContext.UseLegacyTableUi = !useV3;
            if (useV3 && (LocalLiteRunContext.Enabled || _localLitePresentationRequested))
            {
                EnsureLocalLiteV3Setup();
            }
            ApplyTableUiMode();
            if (_latestView != null)
            {
                RenderView(_latestView);
            }
        }

        public void OnToggleUiModeClicked()
        {
            if (_uiModeToggleButton == null || !ConsumeInputLifecycle(_uiModeToggleButton.gameObject)) return;
            SetUseV3Table(LocalLiteRunContext.UseLegacyTableUi);
        }

        public void Bind(
            ITableCommandSink? commandSink,
            IAppNavigation? navigation,
            ISessionView? sessionView,
            Action? onOpenSettlement = null,
            V3OpeningGrant? openingGrant = null)
        {
            Unbind();

            if (LocalLiteRunContext.Enabled || _localLitePresentationRequested)
            {
                EnsureLocalLiteV3Setup();
            }

            _commandSink = commandSink;
            _navigation = navigation;
            _sessionView = sessionView;
            _openingGrant = openingGrant;
            if (_hasLifecycleAcceptedFence)
            {
                string nextSessionId = _sessionView?.Current?.Binding?.SessionId ?? string.Empty;
                bool sourceChanged = _lifecycleFenceSource != null &&
                                     !ReferenceEquals(_lifecycleFenceSource, sessionView);
                bool sessionChanged = string.IsNullOrEmpty(nextSessionId) ||
                                      !string.Equals(nextSessionId, _lifecycleFenceSessionId, StringComparison.Ordinal);
                if (sourceChanged || sessionChanged)
                {
                    // A different coordinator instance owns a different
                    // AcceptedSequence counter. Never carry the old instance's
                    // numeric high-water mark into the new counter domain.
                    _hasLifecycleAcceptedFence = false;
                    _lifecycleAcceptedFence = 0;
                    _lifecycleFenceSessionId = string.Empty;
                    _lifecycleFenceSource = null;
                }
            }
            if (onOpenSettlement != null)
            {
                _onViewSettlement = onOpenSettlement;
            }

            _lifecycleFenceSource = _sessionView;

            // Include publications accepted while no view was attached (plain
            // unbind/rebind), so the first re-attached view is a non-animating
            // baseline rather than a revived old action.
            RecordLifecycleFence();

            if (_sessionView != null)
            {
                if (AnimationsSuspended)
                {
                    _sessionViewDetachedForLifecycle = true;
                    _forceAnimationBaseline = true;
                    OnSessionViewChanged(this, _sessionView.Current);
                }
                else
                {
                    _sessionView.Changed += OnSessionViewChanged;
                    OnSessionViewChanged(this, _sessionView.Current);
                }
            }
            if (_commandSink != null)
            {
                _commandSink.ReceiptResolved += OnReceiptResolved;
            }
        }

        public void Unbind()
        {
            _openingGrant = null;
            _activeOpeningGrant = null;
            _revokedOpeningGrant = null;
            RecordLifecycleFence();
            if (_sessionView != null)
            {
                _sessionView.Changed -= OnSessionViewChanged;
                _sessionView = null;
            }
            _sessionViewDetachedForLifecycle = false;
            _forceAnimationBaseline = false;
            if (_commandSink != null)
            {
                _commandSink.ReceiptResolved -= OnReceiptResolved;
                _commandSink = null;
            }
            _navigation = null;
            _onViewSettlement = null;
            ClearAll();
            _animationQueue.Reset();
            ScrubPrivateDisplay();
            _latestView = null;
            _latestSessionView = null;
            _latestViewAcceptanceSequence = 0;
            _lastVisibleEventMapping = null;
            _interactionState?.ClearSelection();
            CloseAllCheatDialogs();
            CloseCandidateSelectionPanel();
            if (_ownHandPanelRoot != null) _ownHandPanelRoot.SetActive(false);
        }

        public void Initialize(
            IAppNavigation navigation,
            ISessionView? sessionView,
            ITableCommandSink? commandSink,
            Action? onOpenSettlement = null,
            V3OpeningGrant? openingGrant = null)
        {
            _onViewSettlement = onOpenSettlement;
            Bind(commandSink, navigation, sessionView, openingGrant: openingGrant);
        }

        private void OnDestroy()
        {
            Unbind();
            ClearAll();
            if (_v3TableView != null)
            {
                _v3TableView.OwnTileSlotClicked -= OnV3OwnTileSlotClicked;
                _v3TableView.OwnTileSlotPointerDown -= OnV3OwnTileSlotPointerDown;
                _v3TableView.WallSlotClicked -= OnV3WallSlotClicked;
                _v3TableView.WallToggleRequested -= TryToggleV3Wall;
                _v3TableView.WallConfirmRequested -= OnV3WallConfirmRequested;
                _v3TableView.WallTileDropped -= OnV3WallTileDropped;
                _v3TableView.WallKeepRequested -= OnV3WallKeepRequested;
                _v3TableView.WallClearSelectionRequested -= OnV3WallClearSelectionRequested;
                _v3TableView.WallModeRequested -= OnV3WallModeRequested;
                _v3TableView.WallVisibilityChanged -= OnV3WallVisibilityChanged;
            }
            if (_sleeveThirdButton != null) Destroy(_sleeveThirdButton.gameObject);
            if (_specialActionButton != null) Destroy(_specialActionButton.gameObject);
            if (_handSortButton != null) Destroy(_handSortButton.gameObject);
            if (_uiModeToggleButton != null) Destroy(_uiModeToggleButton.gameObject);
            if (_v3TableView != null) Destroy(_v3TableView.gameObject);
        }

        private void OnApplicationPause(bool paused)
        {
            _interactionState?.OnPause(paused);
            _pausedForAnimations = paused;
            if (paused)
            {
                _interactionState?.ClearSelection();
                CloseAllCheatDialogs();
                CloseCandidateSelectionPanel();
                _tileMarkSelectedTiles.Clear();
                _selectedBeamHandTile = null;
                _selectedBeamCandidate = null;
                if (_discardButton != null) _discardButton.interactable = false;
                if (_tsumoButton != null) _tsumoButton.interactable = false;
                if (_riichiButton != null) _riichiButton.interactable = false;
                SuspendAnimationsForLifecycle();
                if (_latestView != null)
                {
                    RenderOwnHand(_latestView);
                    RenderControl(_latestView);
                }
            }
            else
            {
                ResumeAnimationsAfterLifecycle();
                if (_latestView != null)
                {
                    RenderOwnHand(_latestView);
                    RenderControl(_latestView);
                }
            }
        }

        private void OnApplicationFocus(bool hasFocus)
        {
            _focusLostForAnimations = !hasFocus;
            if (!hasFocus)
            {
                _v3TableView?.CloseWall();
                _interactionState?.OnFocusLost();
                _interactionState?.ClearSelection();
                CloseAllCheatDialogs();
                CloseCandidateSelectionPanel();
                _tileMarkSelectedTiles.Clear();
                _selectedBeamHandTile = null;
                _selectedBeamCandidate = null;
                if (_discardButton != null) _discardButton.interactable = false;
                if (_tsumoButton != null) _tsumoButton.interactable = false;
                if (_riichiButton != null) _riichiButton.interactable = false;
                SuspendAnimationsForLifecycle();
                if (_latestView != null)
                {
                    RenderOwnHand(_latestView);
                    RenderControl(_latestView);
                }
            }
            else
            {
                ResumeAnimationsAfterLifecycle();
                if (_latestView != null)
                {
                    RenderOwnHand(_latestView);
                    RenderControl(_latestView);
                }
            }
        }

        private void RecordLifecycleFence()
        {
            if (_sessionView is ISessionViewLifecycleFence fence && fence.AcceptedSequence > 0)
            {
                _hasLifecycleAcceptedFence = true;
                _lifecycleFenceSource = _sessionView;
                _lifecycleAcceptedFence = Math.Max(_lifecycleAcceptedFence, fence.AcceptedSequence);
                _lifecycleFenceSessionId = _latestView?.Identity.SessionId ??
                                           _sessionView.Current?.Binding?.SessionId ??
                                           _lifecycleFenceSessionId;
            }
        }

        private void SuspendAnimationsForLifecycle()
        {
            _markMotionReceipt = null;
            _cheatFeeReceipt = null;
            _beamMotionReceipt = null;
            _sleeveMotionReceipt = null;
            ClearCheatFeeFlash();
            _v3TableView?.CancelMarkPulse();
            _v3TableView?.FastForwardMotion("lifecycle-suspended");
            _v3TableView?.CancelDeclarations();
            RecordLifecycleFence();

            if (_sessionView != null)
            {
                _sessionView.Changed -= OnSessionViewChanged;
                _sessionViewDetachedForLifecycle = true;
            }

            _forceAnimationBaseline = false;
            _lastVisibleEventMapping = null;
            _animationQueue.Clear();
            ClearAnimationBanner();
        }

        private void ResumeAnimationsAfterLifecycle()
        {
            if (AnimationsSuspended)
            {
                return;
            }

            // Include every publication accepted while the view feed was
            // detached, not only the sequence known at suspend entry.
            RecordLifecycleFence();

            if (_sessionView != null && _sessionViewDetachedForLifecycle)
            {
                _sessionView.Changed += OnSessionViewChanged;
                _sessionViewDetachedForLifecycle = false;
                _forceAnimationBaseline = true;
                OnSessionViewChanged(this, _sessionView.Current);
            }
        }

        private void ClearAnimationBanner()
        {
            _animationBannerTimer = 0f;
            if (_animationBannerText != null)
            {
                _animationBannerText.text = string.Empty;
                _animationBannerText.gameObject.SetActive(false);
            }
        }

        public void OnReceiptResolved(object? sender, TableReceiptResolvedEventArgs e)
        {
            if (e == null || e.Command == null) return;
            if (_sleeveMotionReceipt != null && e.Command.Kind == CommandKind.SubmitSleeveBloomChoice &&
                string.Equals(_sleeveMotionReceipt.Request, e.Command.RequestId, StringComparison.Ordinal) &&
                string.Equals(_sleeveMotionReceipt.Identity.ScopeId, e.Command.ScopeId, StringComparison.Ordinal))
            {
                if ((e.Resolution.Disposition == OutboxDisposition.Applied || e.Resolution.ReceiptStatus == Mahjong.Contracts.ReceiptStatus.Applied) &&
                    !e.Resolution.FromReceiptLookup && e.Resolution.CommandVersion.HasValue && e.Resolution.EventSeq.HasValue)
                {
                    _sleeveMotionReceipt.CommandVersion = e.Resolution.CommandVersion.Value.Value;
                    _sleeveMotionReceipt.EventSeq = e.Resolution.EventSeq.Value.Value;
                    _sleeveMotionDiagnostic = 2;
                    TryStartSleeveMotion();
                }
                else if (e.Resolution.Disposition == OutboxDisposition.Rejected || e.Resolution.ReceiptStatus == Mahjong.Contracts.ReceiptStatus.Rejected ||
                    e.Resolution.ReceiptStatus == Mahjong.Contracts.ReceiptStatus.Unknown || e.Resolution.FromReceiptLookup)
                    _sleeveMotionReceipt = null;
            }
            if (_beamMotionReceipt != null && e.Command.Kind == CommandKind.SubmitBeamSwapChoice &&
                string.Equals(_beamMotionReceipt.Request, e.Command.RequestId, StringComparison.Ordinal) &&
                string.Equals(_beamMotionReceipt.Identity.ScopeId, e.Command.ScopeId, StringComparison.Ordinal))
            {
                if ((e.Resolution.Disposition == OutboxDisposition.Applied || e.Resolution.ReceiptStatus == Mahjong.Contracts.ReceiptStatus.Applied) &&
                    !e.Resolution.FromReceiptLookup && e.Resolution.CommandVersion.HasValue && e.Resolution.EventSeq.HasValue)
                {
                    _beamMotionReceipt.CommandVersion = e.Resolution.CommandVersion.Value.Value;
                    _beamMotionReceipt.EventSeq = e.Resolution.EventSeq.Value.Value;
                    _beamMotionDiagnostic = 2;
                    TryStartBeamMotion();
                }
                else if (e.Resolution.Disposition == OutboxDisposition.Rejected || e.Resolution.ReceiptStatus == Mahjong.Contracts.ReceiptStatus.Rejected ||
                    e.Resolution.ReceiptStatus == Mahjong.Contracts.ReceiptStatus.Unknown || e.Resolution.FromReceiptLookup)
                { _beamMotionReceipt = null; _v3TableView?.CloseWall(); }
            }
            if (_cheatFeeReceipt != null && e.Command.Kind == _cheatFeeReceipt.Kind &&
                string.Equals(_cheatFeeReceipt.Request, e.Command.RequestId, StringComparison.Ordinal) &&
                string.Equals(_cheatFeeReceipt.Identity.ScopeId, e.Command.ScopeId, StringComparison.Ordinal))
            {
                if ((e.Resolution.Disposition == OutboxDisposition.Applied || e.Resolution.ReceiptStatus == Mahjong.Contracts.ReceiptStatus.Applied) &&
                    !e.Resolution.FromReceiptLookup && e.Resolution.CommandVersion.HasValue && e.Resolution.EventSeq.HasValue)
                {
                    _cheatFeeReceipt.CommandVersion = e.Resolution.CommandVersion.Value.Value;
                    _cheatFeeReceipt.EventSeq = e.Resolution.EventSeq.Value.Value;
                    TryStartCheatFeeFlash();
                }
                else if (e.Resolution.Disposition == OutboxDisposition.Rejected || e.Resolution.ReceiptStatus == Mahjong.Contracts.ReceiptStatus.Rejected ||
                    e.Resolution.ReceiptStatus == Mahjong.Contracts.ReceiptStatus.Unknown || e.Resolution.FromReceiptLookup)
                    _cheatFeeReceipt = null;
            }
            if (_markMotionReceipt != null && e.Command.Kind == CommandKind.SubmitTileMark &&
                string.Equals(_markMotionReceipt.Request, e.Command.RequestId, StringComparison.Ordinal) &&
                string.Equals(_markMotionReceipt.Identity.ScopeId, e.Command.ScopeId, StringComparison.Ordinal))
            {
                if ((e.Resolution.Disposition == OutboxDisposition.Applied || e.Resolution.ReceiptStatus == Mahjong.Contracts.ReceiptStatus.Applied) &&
                    !e.Resolution.FromReceiptLookup && e.Resolution.CommandVersion.HasValue && e.Resolution.EventSeq.HasValue)
                {
                    _markMotionReceipt.CommandVersion = e.Resolution.CommandVersion.Value.Value;
                    _markMotionReceipt.EventSeq = e.Resolution.EventSeq.Value.Value;
                    TryStartMarkMotion();
                }
                else if (e.Resolution.Disposition == OutboxDisposition.Rejected || e.Resolution.ReceiptStatus == Mahjong.Contracts.ReceiptStatus.Rejected ||
                    e.Resolution.ReceiptStatus == Mahjong.Contracts.ReceiptStatus.Unknown || e.Resolution.FromReceiptLookup)
                    _markMotionReceipt = null;
            }
            if (_interactionState.Pending == null) return;

            var pending = _interactionState.Pending;
            var pendingCmd = pending.Intent.Command;

            // Must match full scope and request id!
            if (!string.Equals(pendingCmd.RequestId.Value, e.Command.RequestId, StringComparison.Ordinal) ||
                !string.Equals(pendingCmd.ScopeId?.Value, e.Command.ScopeId, StringComparison.Ordinal))
            {
                return;
            }

            // Verify identity fence if view exists
            if (_latestView != null)
            {
                if (!string.Equals(_latestView.Identity.ScopeId, e.Command.ScopeId, StringComparison.Ordinal))
                {
                    return;
                }
            }

            var disposition = e.Resolution.Disposition;
            var receiptStatus = e.Resolution.ReceiptStatus;

            bool controlIntent = pendingCmd.Kind == CommandKind.ClaimControl ||
                                 pendingCmd.Kind == CommandKind.ReleaseControl;
            if (disposition == OutboxDisposition.Applied || receiptStatus == Mahjong.Contracts.ReceiptStatus.Applied)
            {
                _interactionState.ApplyClientOutcome(TablePendingOutcome.Applied);
                UpdateStatusText(controlIntent
                    ? "控制权变更已确认，等待牌桌状态确认…"
                    : "操作已确认执行");
            }
            else if (disposition == OutboxDisposition.Recorded || receiptStatus == Mahjong.Contracts.ReceiptStatus.Recorded)
            {
                _interactionState.ApplyClientOutcome(TablePendingOutcome.Recorded);
                UpdateStatusText(controlIntent
                    ? "控制权变更已记录，等待牌桌确认（如未更新请重新进入牌桌）"
                    : "操作已由权威服务器记录");
            }
            else if (disposition == OutboxDisposition.Rejected || receiptStatus == Mahjong.Contracts.ReceiptStatus.Rejected)
            {
                if (_markMotionReceipt != null && string.Equals(_markMotionReceipt.Request, e.Command.RequestId, StringComparison.Ordinal)) _markMotionReceipt = null;
                ClearSubmittedSleeveLatchIfRequest(pendingCmd.RequestId.Value);
                _interactionState.ApplyClientOutcome(TablePendingOutcome.Rejected);
                string reason = FormatRejectionReason(e.Resolution.ReasonCode);
                UpdateStatusText($"操作被服务器拒绝: {reason}");
            }
            else if (receiptStatus == Mahjong.Contracts.ReceiptStatus.Unknown)
            {
                _interactionState.ApplyClientOutcome(TablePendingOutcome.Unknown);
                UpdateStatusText("操作状态未知，等待对账中...");
            }

            if (_latestView != null)
            {
                RefreshInteractionUi(_latestView);
            }
        }

        private void RefreshInteractionUi(PlayerTableViewState view)
        {
            RenderOwnHand(view);
            RenderActionButtons(view);
            RenderCheats(view);
            RenderControl(view);
        }

        private static bool WouldInteractionStateReject(TableInteractionState interactionState, PlayerTableViewState view)
        {
            if (view == null) return true;

            try
            {
                var reqIdentField = typeof(TableInteractionState).GetField("_requiredIdentity", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance);
                if (reqIdentField != null)
                {
                    var reqIdent = reqIdentField.GetValue(interactionState) as PlayerTableIdentity;
                    if (reqIdent != null)
                    {
                        if (!SameBindingIdentity(view.Identity, reqIdent)) return true;
                        if (view.Identity.Generation < reqIdent.Generation) return true;
                        var reqStateVerField = typeof(TableInteractionState).GetField("_requiredStateVersion", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance);
                        ulong reqStateVer = reqStateVerField != null ? (ulong)reqStateVerField.GetValue(interactionState)! : 0;
                        if (view.Identity.Generation == reqIdent.Generation && view.Identity.StateVersion < reqStateVer) return true;
                        return false;
                    }
                }
            }
            catch { }

            try
            {
                var reqGenField = typeof(TableInteractionState).GetField("_requiredGeneration", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance);
                if (reqGenField != null)
                {
                    long reqGen = (long)reqGenField.GetValue(interactionState)!;
                    if (reqGen >= 0 && view.Identity.Generation < reqGen) return true;
                }
            }
            catch { }

            if (interactionState.View == null)
            {
                return false;
            }

            PlayerTableIdentity current = interactionState.View.Identity;
            if (view.Identity.Generation < current.Generation)
            {
                return true;
            }

            if (view.Identity.Generation == current.Generation)
            {
                if (view.Identity.BindingEpoch < current.BindingEpoch)
                {
                    return true;
                }

                if (view.Identity.BindingEpoch == current.BindingEpoch)
                {
                    if (!SameBindingIdentity(view.Identity, current))
                    {
                        return true;
                    }

                    if (view.Identity.StateVersion < current.StateVersion)
                    {
                        return true;
                    }

                    if (!string.Equals(view.Identity.RoundId, current.RoundId, StringComparison.Ordinal) &&
                        view.Identity.StateVersion == current.StateVersion)
                    {
                        return true;
                    }
                }
            }

            return false;
        }

        private static TableAnimationAudience AnimationAudienceFor(PlayerTableViewState view)
        {
            if (view.Identity.Role == PlayerTableRole.Player &&
                view.Identity.IsPrivateAuthorized &&
                view.Identity.Seat >= 0 &&
                view.Identity.Seat <= 3)
            {
                return TableAnimationAudience.Player(view.Identity.Seat);
            }

            return TableAnimationAudience.Spectator();
        }

        private static bool SameBindingIdentity(PlayerTableIdentity left, PlayerTableIdentity right)
        {
            return left.Generation == right.Generation &&
                   string.Equals(left.SessionId, right.SessionId, StringComparison.Ordinal) &&
                   string.Equals(left.RoomId, right.RoomId, StringComparison.Ordinal) &&
                   left.Role == right.Role &&
                   left.Seat == right.Seat &&
                   left.BindingEpoch == right.BindingEpoch &&
                   string.Equals(left.ScopeId, right.ScopeId, StringComparison.Ordinal) &&
                   left.ConnectionEpoch == right.ConnectionEpoch &&
                   left.OwnerEpoch == right.OwnerEpoch;
        }

        private bool IsSupersededByAcceptedAuthority(SessionViewState state)
        {
            SessionAuthority? accepted = (_sessionView as ISessionViewLifecycleFence)?.AcceptedAuthority;
            if (accepted == null || state.AcceptanceSequence <= 0)
            {
                return false;
            }

            if (accepted.AcceptanceSequence <= state.AcceptanceSequence)
            {
                return false;
            }

            return !accepted.Matches(state);
        }

        private bool LatestViewSupersededByAcceptedAuthority()
        {
            SessionAuthority? accepted = (_sessionView as ISessionViewLifecycleFence)?.AcceptedAuthority;
            if (accepted == null || _latestSessionView == null || _latestViewAcceptanceSequence <= 0)
            {
                return false;
            }

            if (accepted.AcceptanceSequence <= _latestViewAcceptanceSequence)
            {
                return false;
            }

            return !accepted.Matches(_latestSessionView);
        }

        public void OnSessionViewChanged(object? sender, SessionViewState state)
        {
            if (state == null) return;
            if (_revokedOpeningGrant != null)
            {
                var old = _revokedOpeningGrant.Binding;
                var incoming = state.Binding;
                bool oldBinding = incoming != null && state.Generation == _revokedOpeningGrant.Generation &&
                    incoming.SessionId == old.SessionId && incoming.RoomId == old.RoomId && incoming.ScopeId == old.ScopeId &&
                    incoming.ConnectionEpoch == old.ConnectionEpoch && incoming.BindingEpoch == old.BindingEpoch && incoming.OwnerEpoch == old.OwnerEpoch;
                var privateView = state.PlayerSnapshot?.PrivateView;
                var control = privateView?.Control;
                bool knownOldPrivate = privateView != null &&
                    ((control != null && control.ControlEpoch <= _revokedOpeningGrant.ControlEpoch) ||
                     (control == null && state.PlayerSnapshot!.StateVersion <= _revokedOpeningGrant.Version &&
                      state.PlayerSnapshot.EventSeq <= _revokedOpeningGrant.Sequence));
                if (state.State == TableConnectionState.Ready && oldBinding && knownOldPrivate)
                    return;
            }
            bool isProjection = state.PlayerSnapshot != null || state.PublicSnapshot != null;
            V3OpeningGrant? opening = isProjection ? _openingGrant : null;
            if (isProjection) _openingGrant = null;
            if (opening != null) OpeningGrantEvaluations++;
            if (IsSupersededByAcceptedAuthority(state))
            {
                return;
            }

            bool lifecycleStale = _hasLifecycleAcceptedFence &&
                                  state.AcceptanceSequence > 0 &&
                                  state.AcceptanceSequence <= _lifecycleAcceptedFence;
            bool forceAnimationBaseline = _forceAnimationBaseline || lifecycleStale;
            _forceAnimationBaseline = false;
            if (_sessionViewDetachedForLifecycle && !forceAnimationBaseline)
            {
                // A callback captured before the lifecycle boundary must not
                // reattach itself or replay old private animation.
                return;
            }

            PlayerTableViewState nextView = _projectionMapper.Project(state);

            // Stale snapshot monotonicity fence:
            if (_latestView != null)
            {
                // 1. Generation monotonicity fence: older generation cannot replace newer generation
                if (nextView.Identity.Generation < _latestView.Identity.Generation)
                {
                    return;
                }

                // 2. StateVersion monotonicity fence: for same session, round and generation, older StateVersion cannot roll back state (even on baseline!)
                if (nextView.Identity.Generation == _latestView.Identity.Generation &&
                    string.Equals(_latestView.Identity.SessionId, nextView.Identity.SessionId, StringComparison.Ordinal) &&
                    string.Equals(_latestView.Identity.RoundId, nextView.Identity.RoundId, StringComparison.Ordinal) &&
                    nextView.Identity.StateVersion < _latestView.Identity.StateVersion)
                {
                    return; // Drop stale snapshot rollback
                }
            }

            // A newer lifecycle can revoke the old binding without carrying a
            // replacement binding. Advance the interaction fence before applying
            // that loss; older and same-generation identities still use the normal
            // monotonic and accepted-authority checks above.
            if (_latestView != null && !nextView.Identity.IsPrivateAuthorized &&
                nextView.Identity.Generation > _latestView.Identity.Generation)
                _interactionState.OnBaselineReset(nextView.Identity.Generation);

            // Pre-check interaction state fence: if interaction state would reject, abort BEFORE mutating animation queue!
            if (WouldInteractionStateReject(_interactionState, nextView))
            {
                Debug.LogWarning("[TablePresenter] Pre-check: InteractionState would reject confirmed view");
                return;
            }

            bool identityChanged = _latestView != null &&
                (_latestView.Identity.Role != nextView.Identity.Role ||
                 _latestView.Identity.Seat != nextView.Identity.Seat ||
                 _latestView.Identity.Generation != nextView.Identity.Generation ||
                 _latestView.Identity.BindingEpoch != nextView.Identity.BindingEpoch);

            bool roundChanged = _latestView != null &&
                !string.Equals(_latestView.Identity.RoundId, nextView.Identity.RoundId, StringComparison.Ordinal);

            bool authorizationChanged = _latestView != null &&
                (_latestView.Identity.IsPrivateAuthorized != nextView.Identity.IsPrivateAuthorized ||
                 (_latestView.Own == null) != (nextView.Own == null));

            bool authorizationLost = !nextView.Identity.IsPrivateAuthorized || state.State != TableConnectionState.Ready || nextView.Own == null;

            TableVisibleEventBatch batch = state.VisibleEventBatch ?? TableVisibleEventBatch.Empty;
            bool batchBaseline = batch.Kind == TableVisibleEventBatchKind.Baseline;
            // A real incremental batch is the source even when its playable
            // list is empty: the Client may have filtered a historical event at
            // or below the accepted baseline watermark. Only the legacy Empty
            // sentinel (Kind=None) may use the snapshot-difference fallback.
            bool hasTypedIncremental = batch.Kind == TableVisibleEventBatchKind.Incremental;
            bool acceptedNewVisualEvents = false;
            bool acceptedNewDifference = false;

            bool duplicateConfirmedBaseline = _latestView != null &&
                state.IsFullBaseline &&
                SameBindingIdentity(_latestView.Identity, nextView.Identity) &&
                _latestView.Identity.StateVersion == nextView.Identity.StateVersion &&
                _latestView.Identity.EventSeq == nextView.Identity.EventSeq &&
                string.Equals(_latestView.Identity.RoundId, nextView.Identity.RoundId, StringComparison.Ordinal);

            bool isBaselineTransition = forceAnimationBaseline ||
                _latestView == null ||
                state.IsFullBaseline ||
                batchBaseline ||
                identityChanged ||
                roundChanged ||
                authorizationChanged;

            if (isBaselineTransition || authorizationLost)
            {
                _markMotionReceipt = null;
                _cheatFeeReceipt = null;
                _beamMotionReceipt = null;
                _sleeveMotionReceipt = null;
                ClearCheatFeeFlash();
                _v3TableView?.CancelMarkPulse();
                _sleeveRevealStart = -1f;
                foreach (Button? button in _v3SleevePreviewButtons) if (button != null) button.transform.localScale = Vector3.one;
            }
            else if (nextView.Own?.Control == null || nextView.Own.Control.ControlledByComputer ||
                (_latestView?.Own?.Control != null && _latestView.Own.Control.ControlEpoch != nextView.Own.Control.ControlEpoch) ||
                (_markMotionReceipt != null && nextView.Own.Control.ControlEpoch != _markMotionReceipt.ControlEpoch))
            {
                _markMotionReceipt = null;
                _cheatFeeReceipt = null;
                _beamMotionReceipt = null;
                _sleeveMotionReceipt = null;
                ClearCheatFeeFlash();
                _v3TableView?.CancelMarkPulse();
            }

            // 3. Animation queue fence: MUST validate animation queue BEFORE mutating interaction state or latestView!
            if (isBaselineTransition)
            {
                // A baseline resets the visual queue and redraws from its
                // snapshot. Its reconciliation-only batch Events are never
                // replayed as new animations.
                _lastVisibleEventMapping = null;
                var baselineResult = _animationQueue.AcceptConfirmedBaseline(nextView);
                if (!baselineResult.Accepted)
                {
                    Debug.LogWarning($"[TablePresenter] AnimationQueue rejected baseline: {baselineResult.Code}");
                    return; // Dropped by animation baseline fence
                }
            }
            else if (hasTypedIncremental)
            {
                // A real incremental typed batch is the only animation source.
                // Map it against the exact projected snapshot and commit the
                // snapshot + event batch atomically. The snapshot difference is
                // deliberately not replayed, so one confirmed action cannot be
                // animated twice.
                ClientVisibleEventMapping mapping = new ClientVisibleEventMapper().Map(batch, nextView, state.Generation);
                if (!mapping.Accepted || mapping.Context == null)
                {
                    Debug.LogWarning($"[TablePresenter] Visible event mapping rejected: {mapping.Code}");
                    return;
                }

                TableAnimationResult eventResult = _animationQueue.AcceptConfirmedIncremental(
                    _latestView!,
                    nextView,
                    mapping.Context,
                    mapping.AnimatedEvents,
                    AnimationAudienceFor(nextView));
                if (!eventResult.Accepted)
                {
                    Debug.LogWarning($"[TablePresenter] AnimationQueue rejected incremental batch: {eventResult.Code}");
                    return;
                }

                _lastVisibleEventMapping = mapping;
                acceptedNewVisualEvents = eventResult.Enqueued > 0;
            }
            else
            {
                // Legacy fake sessions, empty batches and snapshots with no
                // playable events keep the confirmed snapshot-difference
                // fallback. This is not used when a typed batch has playable
                // events, so the two sources cannot double-animate.
                _lastVisibleEventMapping = null;
                var diffResult = _animationQueue.AcceptConfirmedDifference(_latestView!, nextView, isFullBaseline: false);
                if (!diffResult.Accepted)
                {
                    Debug.LogWarning($"[TablePresenter] AnimationQueue rejected difference: {diffResult.Code}");
                    return; // Dropped by animation diff fence (e.g. EventSeq regression)
                }
                acceptedNewDifference = diffResult.Enqueued > 0;
            }

            // 4. Model interaction fence: respect TableInteractionState evaluation
            var prevView = _latestView;
            var applyOutcome = _interactionState.ApplyConfirmedView(nextView);
            if (!applyOutcome.Accepted)
            {
                Debug.LogWarning($"[TablePresenter] InteractionState rejected confirmed view: {applyOutcome.Code} {applyOutcome.Message}");
                return; // Dropped by model fence
            }

            bool canUsePrivateTransition = prevView?.Own?.Control != null && nextView.Own?.Control != null &&
                !prevView.Own.Control.ControlledByComputer && !nextView.Own.Control.ControlledByComputer &&
                prevView.Own.Control.ControlEpoch == nextView.Own.Control.ControlEpoch &&
                SameBindingIdentity(prevView.Identity, nextView.Identity) &&
                string.Equals(prevView.Identity.RoundId, nextView.Identity.RoundId, StringComparison.Ordinal);

            // Capture the accepted call before preempting a still-flying discard.
            // A missing or ambiguous identity deliberately falls back to the
            // confirmed static snapshot instead of fabricating a trajectory.
            ConfirmedVisibleEvent? ownCall = null;
            ConfirmedVisibleEvent? ownCallRinshan = null;
            ConfirmedVisibleEvent? FindKanRinshan(ConfirmedVisibleEvent kan)
            {
                if (!canUsePrivateTransition || prevView?.Own == null || nextView.Own?.DrawnTileId is not uint drawn ||
                    _lastVisibleEventMapping == null || prevView.Own.ClosedTiles.Contains(drawn) || prevView.Own.DrawnTileId == drawn ||
                    nextView.Own.ClosedTiles.Contains(drawn)) return null;
                ConfirmedVisibleEvent? match = null;
                foreach (ConfirmedVisibleEvent ev in _lastVisibleEventMapping.AnimatedEvents)
                {
                    if (ev.Kind != ConfirmedVisibleEventKind.RinshanDraw || ev.Visibility != ConfirmedEventVisibility.Private ||
                        ev.OwnerSeat != nextView.Identity.Seat || ev.Seat != nextView.Identity.Seat ||
                        ev.EventSeq <= kan.EventSeq || ev.EventSeq > nextView.Identity.EventSeq || ev.EventOrdinal <= kan.EventOrdinal ||
                        kan.CommandVersion == 0 || ev.CommandVersion != kan.CommandVersion) continue;
                    if (match != null || ev.TileId != drawn) return null;
                    match = ev;
                }
                return match;
            }
            bool ownClosedKan = false;
            int ownCallGroup = -1;
            var callTiles = new List<uint>();
            var callStarts = new List<V3MotionPose>();
            var callMarks = new List<bool>();
            var callRemaining = new List<uint>();
            var callRemainingStarts = new List<V3MotionPose>();
            var callRemainingMarks = new List<bool>();
            var callRemainingDisabled = new List<bool>();
            if (!isBaselineTransition && !authorizationLost && hasTypedIncremental && acceptedNewVisualEvents &&
                canUsePrivateTransition && prevView?.Own != null && nextView.Own?.Control != null &&
                _v3TableView != null && IsV3TableActive &&
                !nextView.Paused && !AnimationsSuspended && _lastVisibleEventMapping != null)
            {
                int owner = nextView.Identity.Seat;
                PlayerSeatState? oldOwner = prevView.Seat(owner), newOwner = nextView.Seat(owner);
                if (oldOwner != null && newOwner != null && newOwner.Melds.Count == oldOwner.Melds.Count + 1)
                {
                    bool sameGroups = true;
                    for (int i = 0; i < oldOwner.Melds.Count; i++)
                        if (oldOwner.Melds[i].EntityKey != newOwner.Melds[i].EntityKey) sameGroups = false;
                    PlayerMeldState meld = newOwner.Melds[newOwner.Melds.Count - 1];
                    ConfirmedVisibleEvent? candidate = null;
                    foreach (ConfirmedVisibleEvent ev in _lastVisibleEventMapping.AnimatedEvents)
                        if (ev.EventSeq > prevView.Identity.EventSeq && ev.EventSeq <= nextView.Identity.EventSeq && ev.Seat == owner &&
                            ((ev.Kind == ConfirmedVisibleEventKind.PonDeclared && meld.Kind == PlayerMeldKind.Pon) ||
                            (ev.Kind == ConfirmedVisibleEventKind.ChiDeclared && meld.Kind == PlayerMeldKind.Chi) ||
                            (ev.Kind == ConfirmedVisibleEventKind.KanDeclared && meld.Kind == PlayerMeldKind.OpenKan)) &&
                            ev.TileId.HasValue && meld.TileIds.Contains(ev.TileId.Value) && ConfirmedCallMatchesMeld(ev, meld))
                        { if (candidate != null) { candidate = null; sameGroups = false; break; } candidate = ev; }
                    int callCount = meld.Kind == PlayerMeldKind.OpenKan ? 4 : 3;
                    if (sameGroups && candidate != null && !meld.IsPlaceholder && meld.TileIds.Count == callCount &&
                        meld.CalledTileId is uint called && meld.FromSeat >= 0 && meld.FromSeat < 4 && meld.FromSeat != owner)
                    {
                        int calledSlot = meld.FromSeat == (owner + 3) % 4 ? 0 : meld.FromSeat == (owner + 2) % 4 ? 1 : (callCount == 4 ? 3 : 2);
                        var ordered = new uint[callCount]; ordered[calledSlot] = called;
                        int write = 0; bool skipped = false;
                        foreach (uint tile in meld.TileIds)
                        {
                            if (tile == called && !skipped) { skipped = true; continue; }
                            while (write < callCount && write == calledSlot) write++;
                            if (write < callCount) ordered[write++] = tile;
                        }
                        var before = new List<uint>(); var after = new List<uint>();
                        PlayerTableV3Mapper.BuildDisplayedClosedTiles(prevView.Own, IsHandSortEnabled, before);
                        PlayerTableV3Mapper.BuildDisplayedClosedTiles(nextView.Own, IsHandSortEnabled, after);
                        if (prevView.Own.DrawnTileId is uint oldDraw) before.Add(oldDraw);
                        ConfirmedVisibleEvent? rinshan = candidate.Kind == ConfirmedVisibleEventKind.KanDeclared ? FindKanRinshan(candidate) : null;
                        if (nextView.Own.DrawnTileId is uint newDraw && rinshan == null) after.Add(newDraw);
                        PlayerSeatState? oldRiver = prevView.Seat(meld.FromSeat), newRiver = nextView.Seat(meld.FromSeat);
                        int riverIndex = -1;
                        if (oldRiver != null && newRiver != null)
                            for (int i = 0; i < oldRiver.Discards.Count; i++)
                                if (oldRiver.Discards[i].TileId == called) riverIndex = i;
                        bool retained = false;
                        if (newRiver != null) foreach (PlayerDiscardState discard in newRiver.Discards) if (discard.TileId == called) retained = true;
                        if (skipped && riverIndex >= 0 && !retained &&
                            V3HandTransition.TryPairOpenCall(before, after, ordered, called, out int[] sources, out int[] remainingSources))
                        {
                            bool captured = true;
                            int sourceSeat = PlayerTableV3Mapper.MapAbsoluteSeatToRelative(owner, meld.FromSeat);
                            for (int i = 0; i < callCount && captured; i++)
                            {
                                V3MotionPose pose; bool mark = false;
                                captured = sources[i] < 0 ? _v3TableView.TryCaptureCalledRiver(called, sourceSeat, riverIndex, out pose, out mark) :
                                    _v3TableView.TryCaptureOwnSlot(sources[i], out pose, out mark, out _);
                                if (captured) { callTiles.Add(ordered[i]); callStarts.Add(pose); callMarks.Add(mark); }
                            }
                            for (int i = 0; i < remainingSources.Length && captured; i++)
                            {
                                captured = _v3TableView.TryCaptureOwnSlot(remainingSources[i], out V3MotionPose pose, out bool mark, out bool disabled);
                                if (captured) { callRemaining.Add(after[i]); callRemainingStarts.Add(pose); callRemainingMarks.Add(mark); callRemainingDisabled.Add(disabled); }
                            }
                            if (captured) { ownCall = candidate; ownCallRinshan = rinshan; ownCallGroup = newOwner.Melds.Count - 1; }
                        }
                    }
                }
            }

            if (_v3TableView?.PublicCallDiagnostic != null && _lastVisibleEventMapping != null)
            {
                foreach (ConfirmedVisibleEvent inspection in _lastVisibleEventMapping.AnimatedEvents)
                    if (inspection.Kind == ConfirmedVisibleEventKind.KanDeclared && inspection.Seat == nextView.Identity.Seat)
                    {
                        PlayerSeatState? oldSeat = prevView?.Seat(inspection.Seat), newSeat = nextView.Seat(inspection.Seat);
                        _v3TableView.ReportPublicCallInspection(inspection.EventSeq, inspection.EventOrdinal, 0,
                            "own-kan:baseline=" + isBaselineTransition + ":revoked=" + authorizationLost + ":typed=" + hasTypedIncremental +
                            ":accepted=" + acceptedNewVisualEvents + ":private=" + canUsePrivateTransition + ":active=" + IsV3TableActive +
                            ":paused=" + nextView.Paused + ":suspended=" + AnimationsSuspended + ":before=" + (oldSeat?.Melds.Count ?? -1) +
                            ":after=" + (newSeat?.Melds.Count ?? -1) + ":matches=" +
                            (newSeat != null && newSeat.Melds.Count > 0 && ConfirmedCallMatchesMeld(inspection, newSeat.Melds[newSeat.Melds.Count - 1])));
                    }
            }
            if (ownCall == null && !isBaselineTransition && !authorizationLost && hasTypedIncremental && acceptedNewVisualEvents &&
                canUsePrivateTransition && prevView?.Own != null && nextView.Own?.Control != null &&
                _v3TableView != null && IsV3TableActive && !nextView.Paused && !AnimationsSuspended && _lastVisibleEventMapping != null)
            {
                callTiles.Clear(); callStarts.Clear(); callMarks.Clear(); callRemaining.Clear(); callRemainingStarts.Clear();
                callRemainingMarks.Clear(); callRemainingDisabled.Clear();
                int owner = nextView.Identity.Seat;
                PlayerSeatState? oldOwner = prevView.Seat(owner), newOwner = nextView.Seat(owner);
                if (oldOwner != null && newOwner != null && newOwner.Melds.Count == oldOwner.Melds.Count + 1)
                {
                    bool same = true;
                    for (int i = 0; i < oldOwner.Melds.Count; i++) if (oldOwner.Melds[i].EntityKey != newOwner.Melds[i].EntityKey) same = false;
                    PlayerMeldState meld = newOwner.Melds[newOwner.Melds.Count - 1];
                    ConfirmedVisibleEvent? candidate = null;
                    foreach (ConfirmedVisibleEvent ev in _lastVisibleEventMapping.AnimatedEvents)
                        if (ev.EventSeq > prevView.Identity.EventSeq && ev.EventSeq <= nextView.Identity.EventSeq &&
                            ev.Kind == ConfirmedVisibleEventKind.KanDeclared && ev.Seat == owner &&
                            ev.Visibility == ConfirmedEventVisibility.Public &&
                            meld.Kind == PlayerMeldKind.ClosedKan && !meld.IsPlaceholder && ConfirmedCallMatchesMeld(ev, meld))
                        { if (candidate != null) { same = false; break; } candidate = ev; }
                    if (_v3TableView.PublicCallDiagnostic != null)
                        foreach (ConfirmedVisibleEvent inspection in _lastVisibleEventMapping.AnimatedEvents)
                            if (inspection.Kind == ConfirmedVisibleEventKind.KanDeclared && inspection.Seat == owner)
                                _v3TableView.ReportPublicCallInspection(inspection.EventSeq, inspection.EventOrdinal, 0,
                                    "own-kan-candidate:same=" + same + ":candidate=" + (candidate != null) + ":kind=" + meld.Kind +
                                    ":placeholder=" + meld.IsPlaceholder + ":count=" + meld.TileIds.Count);
                    if (same && candidate != null && meld.TileIds.Count == 4)
                    {
                        var before = new List<uint>(); var after = new List<uint>();
                        PlayerTableV3Mapper.BuildDisplayedClosedTiles(prevView.Own, IsHandSortEnabled, before);
                        PlayerTableV3Mapper.BuildDisplayedClosedTiles(nextView.Own!, IsHandSortEnabled, after);
                        if (prevView.Own.DrawnTileId is uint oldDraw) before.Add(oldDraw);
                        ConfirmedVisibleEvent? rinshan = FindKanRinshan(candidate);
                        if (nextView.Own!.DrawnTileId is uint newDraw && rinshan == null) after.Add(newDraw);
                        bool paired = V3HandTransition.TryPairClosedKan(before, after, meld.TileIds, out int[] sources, out int[] remainingSources);
                        if (_v3TableView.PublicCallDiagnostic != null)
                            _v3TableView.ReportPublicCallInspection(candidate.EventSeq, candidate.EventOrdinal, 0,
                                "own-kan-pair:before=" + before.Count + ":after=" + after.Count + ":rinshan=" + (rinshan != null) + ":paired=" + paired);
                        if (paired)
                        {
                            bool captured = true;
                            for (int i = 0; i < sources.Length && captured; i++)
                            {
                                captured = _v3TableView.TryCaptureOwnSlot(sources[i], out V3MotionPose pose, out bool mark, out _);
                                if (captured) { callTiles.Add(meld.TileIds[i]); callStarts.Add(pose); callMarks.Add(mark); }
                            }
                            for (int i = 0; i < remainingSources.Length && captured; i++)
                            {
                                captured = _v3TableView.TryCaptureOwnSlot(remainingSources[i], out V3MotionPose pose, out bool mark, out bool disabled);
                                if (captured) { callRemaining.Add(after[i]); callRemainingStarts.Add(pose); callRemainingMarks.Add(mark); callRemainingDisabled.Add(disabled); }
                            }
                            if (_v3TableView.PublicCallDiagnostic != null)
                                _v3TableView.ReportPublicCallInspection(candidate.EventSeq, candidate.EventOrdinal, 0, "own-kan-capture=" + captured);
                            if (captured) { ownCall = candidate; ownCallRinshan = rinshan; ownCallGroup = newOwner.Melds.Count - 1; ownClosedKan = true; }
                        }
                    }
                }
            }

            ConfirmedVisibleEvent? addedCall = null;
            ConfirmedVisibleEvent? addedCallRinshan = null;
            int addedSeat = -1, addedGroup = -1;
            uint addedTile = 0;
            V3MotionPose? addedStart = null;
            bool addedMarked = false;
            var opponentAddedCalls = new List<(ConfirmedVisibleEvent ev, int seat, int group, uint tile, V3MotionPose? start, bool marked)>();
            var addedTargets = new HashSet<(int seat, int group)>();
            var ambiguousAddedTargets = new HashSet<(int seat, int group)>();
            if (!isBaselineTransition && !authorizationLost && hasTypedIncremental && acceptedNewVisualEvents &&
                prevView != null && _v3TableView != null && IsV3TableActive && !nextView.Paused && !AnimationsSuspended && _lastVisibleEventMapping != null)
            {
                foreach (ConfirmedVisibleEvent ev in _lastVisibleEventMapping.AnimatedEvents)
                {
                    int caller = ev.Seat;
                    if (ev.EventSeq <= prevView.Identity.EventSeq || ev.EventSeq > nextView.Identity.EventSeq ||
                        ev.Kind != ConfirmedVisibleEventKind.KanDeclared || ev.KanType != ProtocolMeldType.AddedKan || caller < 0 || caller > 3) continue;
                    PlayerSeatState? oldSeat = prevView.Seat(caller), newSeat = nextView.Seat(caller);
                    if (oldSeat == null || newSeat == null) continue;
                    bool preserved = V3ConfirmedMeldReconciliation.PreservesOldMelds(oldSeat.Melds, newSeat.Melds,
                        _lastVisibleEventMapping.AnimatedEvents.Where(item => item.Seat == caller && item.EventSeq > prevView.Identity.EventSeq && item.EventSeq <= nextView.Identity.EventSeq).ToArray());
                    bool matched = V3ConfirmedAddedKan.TryMatch(oldSeat.Melds, newSeat.Melds, ev, out int changed);
                    if (_v3TableView.PublicCallDiagnostic != null && caller != nextView.Identity.Seat)
                        _v3TableView.ReportPublicCallInspection(ev.EventSeq, ev.EventOrdinal,
                            PlayerTableV3Mapper.MapAbsoluteSeatToRelative(nextView.Identity.Seat, caller),
                            "added-kan:before=" + oldSeat.Melds.Count + ":after=" + newSeat.Melds.Count + ":preserved=" + preserved + ":matched=" + matched);
                    if (!preserved || !matched) continue;
                    PlayerMeldState meld = newSeat.Melds[changed];
                    uint tile = meld.TileIds[3]; V3MotionPose? source = null; bool mark = false;
                    var pendingRemaining = new List<uint>(); var pendingStarts = new List<V3MotionPose>();
                    var pendingMarks = new List<bool>(); var pendingDisabled = new List<bool>();
                    ConfirmedVisibleEvent? rinshan = caller == nextView.Identity.Seat ? FindKanRinshan(ev) : null;
                    if (caller == nextView.Identity.Seat)
                    {
                        if (ownCall != null) continue;
                        if (!canUsePrivateTransition || prevView.Own?.Control == null || nextView.Own?.Control == null) continue;
                        var before = new List<uint>(); var after = new List<uint>();
                        PlayerTableV3Mapper.BuildDisplayedClosedTiles(prevView.Own, IsHandSortEnabled, before);
                        PlayerTableV3Mapper.BuildDisplayedClosedTiles(nextView.Own, IsHandSortEnabled, after);
                        if (prevView.Own.DrawnTileId is uint oldDraw) before.Add(oldDraw);
                        if (nextView.Own.DrawnTileId is uint newDraw && rinshan == null) after.Add(newDraw);
                        if (!V3HandTransition.TryPair(before, after, tile, out int sourceSlot, out int[] sources) ||
                            !_v3TableView.TryCaptureOwnSlot(sourceSlot, out V3MotionPose pose, out mark, out _)) continue;
                        source = pose; bool captured = true;
                        for (int i = 0; i < sources.Length && captured; i++)
                        {
                            captured = _v3TableView.TryCaptureOwnSlot(sources[i], out V3MotionPose remainingPose, out bool remainingMark, out bool disabled);
                            if (captured) { pendingRemaining.Add(after[i]); pendingStarts.Add(remainingPose); pendingMarks.Add(remainingMark); pendingDisabled.Add(disabled); }
                        }
                        if (!captured) continue;
                    }
                    else
                    {
                        int screen = PlayerTableV3Mapper.MapAbsoluteSeatToRelative(nextView.Identity.Seat, caller);
                        var target = (screen, changed);
                        if (!addedTargets.Add(target)) { ambiguousAddedTargets.Add(target); continue; }
                        opponentAddedCalls.Add((ev, screen, changed, tile, source, mark));
                        continue;
                    }
                    if (addedCall != null) { addedCall = null; break; }
                    callRemaining.Clear(); callRemaining.AddRange(pendingRemaining);
                    callRemainingStarts.Clear(); callRemainingStarts.AddRange(pendingStarts);
                    callRemainingMarks.Clear(); callRemainingMarks.AddRange(pendingMarks);
                    callRemainingDisabled.Clear(); callRemainingDisabled.AddRange(pendingDisabled);
                    addedCall = ev; addedCallRinshan = rinshan; addedSeat = PlayerTableV3Mapper.MapAbsoluteSeatToRelative(nextView.Identity.Seat, caller);
                    addedGroup = changed; addedTile = tile; addedStart = source; addedMarked = mark;
                }
            }
            opponentAddedCalls.RemoveAll(item => ambiguousAddedTargets.Contains((item.seat, item.group)));

            var publicCalls = new List<(ConfirmedVisibleEvent ev, int seat, int group, int slot, uint[] tiles, V3MotionPose? start, bool marked, int source)>();
            var publicCallTargets = new HashSet<(int seat, int group)>();
            var ambiguousPublicTargets = new HashSet<(int seat, int group)>();
            if (!isBaselineTransition && !authorizationLost && hasTypedIncremental && acceptedNewVisualEvents &&
                prevView != null && _v3TableView != null && IsV3TableActive && !nextView.Paused && !AnimationsSuspended && _lastVisibleEventMapping != null)
            {
                foreach (ConfirmedVisibleEvent ev in _lastVisibleEventMapping.AnimatedEvents)
                {
                    int caller = ev.Seat;
                    if (ev.EventSeq <= prevView.Identity.EventSeq || ev.EventSeq > nextView.Identity.EventSeq ||
                        caller < 0 || caller > 3 || caller == nextView.Identity.Seat || !ev.TileId.HasValue ||
                        ev.Visibility != ConfirmedEventVisibility.Public) continue;
                    PlayerSeatState? oldSeat = prevView.Seat(caller), newSeat = nextView.Seat(caller);
                    if (oldSeat == null || newSeat == null || newSeat.Melds.Count <= oldSeat.Melds.Count) continue;
                    var oldKeys = new HashSet<string>(StringComparer.Ordinal);
                    var newKeys = new HashSet<string>(StringComparer.Ordinal);
                    bool same = true;
                    foreach (var old in oldSeat.Melds) if (!oldKeys.Add(old.EntityKey)) same = false;
                    foreach (var current in newSeat.Melds) if (!newKeys.Add(current.EntityKey)) same = false;
                    if (!V3ConfirmedMeldReconciliation.PreservesOldMelds(oldSeat.Melds, newSeat.Melds,
                        _lastVisibleEventMapping.AnimatedEvents.Where(item => item.Seat == caller && item.EventSeq > prevView.Identity.EventSeq && item.EventSeq <= nextView.Identity.EventSeq).ToArray())) same = false;
                    int matchedGroup = -1;
                    for (int i = 0; i < newSeat.Melds.Count; i++)
                    {
                        if (oldKeys.Contains(newSeat.Melds[i].EntityKey)) continue;
                        if (!ConfirmedCallMatchesMeld(ev, newSeat.Melds[i])) continue;
                        if (matchedGroup >= 0) { matchedGroup = -2; break; }
                        matchedGroup = i;
                    }
                    if (matchedGroup < 0) continue;
                    PlayerMeldState meld = newSeat.Melds[matchedGroup];
                    int count = meld.Kind == PlayerMeldKind.OpenKan ? 4 : 3;
                    bool matchingKind = (ev.Kind == ConfirmedVisibleEventKind.ChiDeclared && meld.Kind == PlayerMeldKind.Chi) ||
                        (ev.Kind == ConfirmedVisibleEventKind.PonDeclared && meld.Kind == PlayerMeldKind.Pon) ||
                        (ev.Kind == ConfirmedVisibleEventKind.KanDeclared && meld.Kind == PlayerMeldKind.OpenKan);
                    if (!same || !matchingKind || meld.IsPlaceholder || meld.TileIds.Count != count || !meld.TileIds.Contains(ev.TileId.Value) || !ConfirmedCallMatchesMeld(ev, meld) ||
                        !(meld.CalledTileId is uint called) || meld.FromSeat < 0 || meld.FromSeat > 3 || meld.FromSeat == caller ||
                        new HashSet<uint>(meld.TileIds).Count != count || !meld.TileIds.Contains(called)) continue;
                    if (ev.Kind != ConfirmedVisibleEventKind.KanDeclared && ev.SourceSeat != meld.FromSeat)
                    {
                        _v3TableView.ReportRejectedPublicCall(ev.EventSeq, ev.EventOrdinal,
                            PlayerTableV3Mapper.MapAbsoluteSeatToRelative(nextView.Identity.Seat, caller), "source-conflict");
                        continue;
                    }
                    PlayerSeatState? oldRiver = prevView.Seat(meld.FromSeat), newRiver = nextView.Seat(meld.FromSeat);
                    int riverIndex = -1;
                    if (oldRiver != null) for (int i = 0; i < oldRiver.Discards.Count; i++) if (oldRiver.Discards[i].TileId == called) riverIndex = i;
                    bool retained = newRiver == null || newRiver.Discards.Any(d => d.TileId == called);
                    if (retained) continue;
                    int sourceScreen = PlayerTableV3Mapper.MapAbsoluteSeatToRelative(nextView.Identity.Seat, meld.FromSeat);
                    V3MotionPose? start = null; bool mark = false;
                    if (_v3TableView.TryCaptureCalledRiver(called, sourceScreen, riverIndex, out V3MotionPose captured, out mark)) start = captured;
                    else if (riverIndex >= 0) continue;
                    int slot = meld.FromSeat == (caller + 3) % 4 ? 0 : meld.FromSeat == (caller + 2) % 4 ? 1 : (count == 4 ? 3 : 2);
                    var ordered = new uint[count]; ordered[slot] = called;
                    int write = 0;
                    foreach (uint tile in meld.TileIds)
                    {
                        if (tile == called) continue;
                        while (write < count && write == slot) write++;
                        if (write < count) ordered[write++] = tile;
                    }
                    int screenSeat = PlayerTableV3Mapper.MapAbsoluteSeatToRelative(nextView.Identity.Seat, caller);
                    var target = (screenSeat, matchedGroup);
                    if (!publicCallTargets.Add(target))
                    {
                        ambiguousPublicTargets.Add(target);
                        _v3TableView.ReportRejectedPublicCall(ev.EventSeq, ev.EventOrdinal, screenSeat, "ambiguous-target");
                        continue;
                    }
                    _v3TableView.ReportPlannedPublicCall(ev.EventSeq, ev.EventOrdinal, screenSeat, ev.Kind.ToString());
                    publicCalls.Add((ev, screenSeat, target.Item2, slot, ordered, start, mark, sourceScreen));
                }
            }
            if (ambiguousPublicTargets.Count > 0)
            {
                foreach (var call in publicCalls)
                    if (ambiguousPublicTargets.Contains((call.seat, call.group)))
                        _v3TableView?.ReportRejectedPublicCall(call.ev.EventSeq, call.ev.EventOrdinal, call.seat, "ambiguous-target");
                publicCalls.RemoveAll(call => ambiguousPublicTargets.Contains((call.seat, call.group)));
            }
            // Two new groups cannot both acquire the same physical discard. Reject
            // both claims before transferring any current animation ownership.
            var sourceClaims = new List<V3ConfirmedClaim>();
            foreach (var call in publicCalls)
                sourceClaims.Add(new V3ConfirmedClaim(call.tiles[call.slot], call.ev.EventSeq, call.ev.EventOrdinal));
            if (ownCall != null && !ownClosedKan)
            {
                var ownerSeat = nextView.Seat(nextView.Identity.Seat);
                if (ownerSeat != null && ownCallGroup >= 0 && ownCallGroup < ownerSeat.Melds.Count &&
                    ownerSeat.Melds[ownCallGroup].CalledTileId is uint called)
                    sourceClaims.Add(new V3ConfirmedClaim(called, ownCall.EventSeq, ownCall.EventOrdinal));
            }
            var rejectedClaimEvents = V3ConfirmedClaims.Rejected(sourceClaims);
            var rejectedClaimCommands = new HashSet<ulong>();
            if (rejectedClaimEvents.Count > 0 && _lastVisibleEventMapping != null)
                foreach (var ev in _lastVisibleEventMapping.AnimatedEvents)
                    if (rejectedClaimEvents.Contains((ev.EventSeq, ev.EventOrdinal)) && ev.CommandVersion != 0)
                        rejectedClaimCommands.Add(ev.CommandVersion);
            foreach (var call in publicCalls)
                if (rejectedClaimEvents.Contains((call.ev.EventSeq, call.ev.EventOrdinal)))
                    _v3TableView?.ReportRejectedPublicCall(call.ev.EventSeq, call.ev.EventOrdinal, call.seat, "ambiguous-source-entity");
            publicCalls.RemoveAll(call => rejectedClaimEvents.Contains((call.ev.EventSeq, call.ev.EventOrdinal)));
            if (ownCall != null && rejectedClaimEvents.Contains((ownCall.EventSeq, ownCall.EventOrdinal)))
            { ownCall = null; ownCallRinshan = null; }
            bool IsRejectedConsequence(ConfirmedVisibleEvent? candidate)
            {
                if (candidate == null || candidate.CommandVersion == 0 || !rejectedClaimCommands.Contains(candidate.CommandVersion) ||
                    _lastVisibleEventMapping == null) return false;
                foreach (var cause in _lastVisibleEventMapping.AnimatedEvents)
                    if (rejectedClaimEvents.Contains((cause.EventSeq, cause.EventOrdinal)) &&
                        V3ConfirmedClaims.IsConsequence(cause.EventSeq, cause.EventOrdinal, cause.CommandVersion,
                            candidate.EventSeq, candidate.EventOrdinal, candidate.CommandVersion)) return true;
                return false;
            }
            publicCalls.RemoveAll(call => IsRejectedConsequence(call.ev));
            opponentAddedCalls.RemoveAll(call => IsRejectedConsequence(call.ev));
            if (IsRejectedConsequence(ownCall)) ownCall = null;
            if (IsRejectedConsequence(addedCall)) addedCall = null;
            var publicClosedKans = new List<(ulong seq, uint ordinal, int seat, int group)>();
            if (!isBaselineTransition && !authorizationLost && hasTypedIncremental && prevView != null &&
                _lastVisibleEventMapping != null && _v3TableView != null && IsV3TableActive && !nextView.Paused && !AnimationsSuspended)
            {
                foreach (ClientVisibleStateOnlyEvent item in _lastVisibleEventMapping.StateOnlyEvents)
                {
                    var ev = item.Source;
                    if (item.ReasonCode != ClientVisibleEventStateOnlyCodes.RedactedClosedKan || ev.Seat < 0 || ev.Seat > 3 ||
                        ev.Seat == nextView.Identity.Seat || ev.EventSeq <= prevView.Identity.EventSeq || ev.EventSeq > nextView.Identity.EventSeq) continue;
                    PlayerSeatState? oldSeat = prevView.Seat(ev.Seat), newSeat = nextView.Seat(ev.Seat);
                    if (oldSeat == null || newSeat == null || !oldSeat.HasPublicData || !newSeat.HasPublicData) continue;
                    var coordinates = new HashSet<(ulong seq, uint ordinal)>();
                    foreach (ClientVisibleStateOnlyEvent other in _lastVisibleEventMapping.StateOnlyEvents)
                        if (other.ReasonCode == ClientVisibleEventStateOnlyCodes.RedactedClosedKan && other.Source.Seat == ev.Seat &&
                            other.Source.EventSeq > prevView.Identity.EventSeq && other.Source.EventSeq <= nextView.Identity.EventSeq)
                            coordinates.Add((other.Source.EventSeq, other.Source.EventOrdinal));
                    int screen = PlayerTableV3Mapper.MapAbsoluteSeatToRelative(nextView.Identity.Seat, ev.Seat);
                    if (V3ConfirmedClosedKan.TryMatch(oldSeat.Melds, newSeat.Melds, coordinates.Count,
                        _lastVisibleEventMapping.AnimatedEvents.Where(other => other.Seat == ev.Seat && other.EventSeq > prevView.Identity.EventSeq && other.EventSeq <= nextView.Identity.EventSeq).ToArray(), out int group))
                    {
                        if (publicClosedKans.Any(k => k.seq == ev.EventSeq && k.ordinal == ev.EventOrdinal && k.seat == screen)) continue;
                        _v3TableView.ReportPlannedPublicCall(ev.EventSeq, ev.EventOrdinal, screen, "redacted-closed-kan");
                        publicClosedKans.Add((ev.EventSeq, ev.EventOrdinal, screen, group));
                    }
                    else
                    {
                        _v3TableView.ReportRejectedPublicCall(ev.EventSeq, ev.EventOrdinal, screen, "ambiguous-redacted-placeholder");
                        if (_v3TableView.PublicCallDiagnostic != null)
                            _v3TableView.ReportPublicCallInspection(ev.EventSeq, ev.EventOrdinal, screen,
                                "before=" + oldSeat.Melds.Count + ":after=" + newSeat.Melds.Count +
                                ":before-placeholders=" + oldSeat.Melds.Count(m => m.IsPlaceholder) +
                                ":after-placeholders=" + newSeat.Melds.Count(m => m.IsPlaceholder) + ":events=" + coordinates.Count);
                    }
                }
            }

            int visualRiichiSeat = -1;
            var visualDoraIndices = new List<(int index, ulong seq, uint ordinal)>();
            if (!isBaselineTransition && !authorizationLost && hasTypedIncremental && acceptedNewVisualEvents &&
                prevView != null && _lastVisibleEventMapping != null && !nextView.Paused && IsV3TableActive && !AnimationsSuspended)
            {
                foreach (ConfirmedVisibleEvent ev in _lastVisibleEventMapping.AnimatedEvents)
                {
                    if (ev.EventSeq <= prevView.Identity.EventSeq || ev.EventSeq > nextView.Identity.EventSeq ||
                        ev.Kind != ConfirmedVisibleEventKind.RiichiDeclared || ev.Seat < 0 || ev.Seat > 3) continue;
                    PlayerSeatState? oldSeat = prevView.Seat(ev.Seat), newSeat = nextView.Seat(ev.Seat);
                    if (oldSeat == null || newSeat == null || !oldSeat.HasPublicData || !newSeat.HasPublicData || oldSeat.Riichi || !newSeat.Riichi) continue;
                    if (visualRiichiSeat >= 0) { visualRiichiSeat = -1; break; }
                    visualRiichiSeat = PlayerTableV3Mapper.MapAbsoluteSeatToRelative(nextView.Identity.Seat, ev.Seat);
                }
                var oldDora = prevView.Board.DoraIndicators; var newDora = nextView.Board.DoraIndicators;
                if (newDora.Count > oldDora.Count)
                {
                    bool prefix = true;
                    for (int i = 0; i < oldDora.Count; i++) if (oldDora[i] != newDora[i]) prefix = false;
                    if (prefix)
                    {
                        var reveals = new List<ConfirmedVisibleEvent>();
                        foreach (ConfirmedVisibleEvent ev in _lastVisibleEventMapping.AnimatedEvents)
                            if (ev.Kind == ConfirmedVisibleEventKind.DoraRevealed && ev.TileId.HasValue &&
                                ev.EventSeq > prevView.Identity.EventSeq && ev.EventSeq <= nextView.Identity.EventSeq) reveals.Add(ev);
                        reveals.Sort((a, b) => V3ConfirmedQueueAdmission.Compare(a.EventSeq, a.EventOrdinal, b.EventSeq, b.EventOrdinal));
                        bool exact = reveals.Count == newDora.Count - oldDora.Count;
                        for (int i = 0; exact && i < reveals.Count; i++) if (reveals[i].TileId != newDora[oldDora.Count + i]) exact = false;
                        if (exact) for (int i = 0; i < reveals.Count; i++) visualDoraIndices.Add((oldDora.Count + i, reveals[i].EventSeq, reveals[i].EventOrdinal));
                    }
                }
            }

            if (isBaselineTransition)
            {
                _v3TableView?.ResetMotionContext(authorizationLost ? "authorization-lost" : "baseline"); ClearResponseFades();
                _v3LatestDiscardSeat = -1; _v3LatestDiscardTile = null;
            }

            bool activeMeldMotion = _v3TableView?.HasAnonymousKanMotion == true;
            bool activeCheatMotion = false;
            if (_v3TableView != null)
                for (int i = 0; i < _v3TableView.ActiveMotionCount; i++)
                {
                    V3MotionPlan track = _v3TableView.GetActiveMotion(i);
                    if (track.MeldGroup >= 0) activeMeldMotion = true;
                    if (track.Kind == V3MotionKind.SleeveDraw || track.Kind == V3MotionKind.SleeveRinshan ||
                        track.Kind == V3MotionKind.BeamIn || track.Kind == V3MotionKind.BeamOut) activeCheatMotion = true;
                }
            bool sameDecision = nextView.Own?.Decision != null && prevView?.Own?.Decision != null &&
                string.Equals(nextView.Own.Decision.DecisionId, prevView.Own.Decision.DecisionId, StringComparison.Ordinal) &&
                nextView.Own.Decision.ControlEpoch == prevView.Own.Decision.ControlEpoch;
            // A confirmed call or exchange and the following discard decision can
            // arrive in separate projections of the same authoritative state. The
            // latter is not a new game action and must not cancel those tracks.
            bool pendingOwnCall = _v3TableView?.HasPendingOwnCall == true;
            bool sameStateDecisionArrival = (activeMeldMotion || activeCheatMotion || pendingOwnCall) && prevView?.Own?.Decision == null && nextView.Own?.Decision != null &&
                prevView != null && prevView.Identity.StateVersion == nextView.Identity.StateVersion &&
                prevView.Identity.EventSeq == nextView.Identity.EventSeq && SameBindingIdentity(prevView.Identity, nextView.Identity) &&
                string.Equals(prevView.Identity.RoundId, nextView.Identity.RoundId, StringComparison.Ordinal);
            bool decisionPreemptedMotion = _v3TableView?.HasMotionToSettle == true && nextView.Own?.Decision != null &&
                !((activeMeldMotion || pendingOwnCall) && (sameDecision || sameStateDecisionArrival)) &&
                !(activeCheatMotion && prevView != null && prevView.Identity.StateVersion == nextView.Identity.StateVersion &&
                  prevView.Identity.EventSeq == nextView.Identity.EventSeq && (sameDecision || sameStateDecisionArrival));
            if (_v3TableView?.OpeningActive == true && prevView != null &&
                (prevView.Identity.StateVersion != nextView.Identity.StateVersion || prevView.Identity.EventSeq != nextView.Identity.EventSeq ||
                 !SameBindingIdentity(prevView.Identity, nextView.Identity) || prevView.Identity.RoundId != nextView.Identity.RoundId))
                _v3TableView.FastForwardMotion();
            if (_v3TableView?.HasMotionToSettle == true)
            {
                if (isBaselineTransition || authorizationLost || decisionPreemptedMotion ||
                    nextView.Paused || nextView.Own?.Control == null || nextView.Own.Control.ControlledByComputer ||
                    prevView?.Identity.OwnerEpoch != nextView.Identity.OwnerEpoch ||
                    prevView?.Identity.ConnectionEpoch != nextView.Identity.ConnectionEpoch ||
                    prevView?.Own?.Control?.ControlEpoch != nextView.Own.Control.ControlEpoch)
                {
                    if (_sleeveMotionDiagnostic == 8) _sleeveMotionDiagnostic = decisionPreemptedMotion ? 9 : 10;
                    _v3TableView.FastForwardMotion(isBaselineTransition ? "baseline" : authorizationLost ? "authorization-lost" :
                        decisionPreemptedMotion ? "decision-preempted" : nextView.Paused ? "paused" : "control-or-binding-changed");
                    if (isBaselineTransition || authorizationLost || nextView.Paused)
                        _v3TableView.CancelDeclarations(resetCoordinate: authorizationLost);
                }
                else
                {
                    // Transfer only after authority, lifecycle and decision preemption
                    // are known safe, but before the old river slot is checked.
                    if (!AnimationsSuspended && _v3TableView != null)
                    {
                        if (ownCall != null && !ownClosedKan)
                        {
                            var ownerSeat = nextView.Seat(nextView.Identity.Seat);
                            if (ownerSeat != null && ownCallGroup >= 0 && ownCallGroup < ownerSeat.Melds.Count)
                            {
                                var ownMeld = ownerSeat.Melds[ownCallGroup];
                                if (ownMeld.CalledTileId is uint called && ownMeld.FromSeat >= 0 && ownMeld.FromSeat < 4)
                                {
                                    int source = PlayerTableV3Mapper.MapAbsoluteSeatToRelative(nextView.Identity.Seat, ownMeld.FromSeat);
                                    if (_v3TableView.HasMovingDiscard(called, source) &&
                                        !_v3TableView.TryTransferCalledDiscard(called, source, ownCall.EventSeq, ownCall.EventOrdinal))
                                    {
                                        rejectedClaimEvents.Add((ownCall.EventSeq, ownCall.EventOrdinal));
                                        if (ownCall.CommandVersion != 0) rejectedClaimCommands.Add(ownCall.CommandVersion);
                                        _v3TableView.ReportRejectedPublicCall(ownCall.EventSeq, ownCall.EventOrdinal, 0, "discard-transfer-failed");
                                        ownCall = null; ownCallRinshan = null;
                                    }
                                }
                            }
                        }
                        publicCalls.Sort((a, b) => V3ConfirmedQueueAdmission.Compare(a.ev.EventSeq, a.ev.EventOrdinal, b.ev.EventSeq, b.ev.EventOrdinal));
                        for (int i = 0; i < publicCalls.Count;)
                        {
                            var call = publicCalls[i]; uint tile = call.tiles[call.slot];
                            if (IsRejectedConsequence(call.ev)) { publicCalls.RemoveAt(i); continue; }
                            if (!_v3TableView.HasMovingDiscard(tile, call.source) ||
                                _v3TableView.TryTransferCalledDiscard(tile, call.source, call.ev.EventSeq, call.ev.EventOrdinal)) { i++; continue; }
                            rejectedClaimEvents.Add((call.ev.EventSeq, call.ev.EventOrdinal));
                            if (call.ev.CommandVersion != 0) rejectedClaimCommands.Add(call.ev.CommandVersion);
                            _v3TableView.ReportRejectedPublicCall(call.ev.EventSeq, call.ev.EventOrdinal, call.seat, "discard-transfer-failed");
                            publicCalls.RemoveAt(i);
                        }
                    }
                    var activeHand = new List<uint>();
                    if (nextView.Own != null)
                    {
                        PlayerTableV3Mapper.BuildDisplayedClosedTiles(nextView.Own, IsHandSortEnabled, activeHand);
                        if (nextView.Own.DrawnTileId is uint activeDraw) activeHand.Add(activeDraw);
                    }
                    for (int i = 0; i < _v3TableView.ActiveMotionCount; i++)
                    {
                        V3MotionPlan track = _v3TableView.GetActiveMotion(i);
                        if (track.Kind == V3MotionKind.BeamOut) continue;
                        if (track.Kind == V3MotionKind.HandReorder || track.Kind == V3MotionKind.Draw || track.Kind == V3MotionKind.RinshanDraw || track.Kind == V3MotionKind.BeamIn || track.Kind == V3MotionKind.SleeveDraw || track.Kind == V3MotionKind.SleeveRinshan)
                        {
                            if (track.RiverIndex >= activeHand.Count || activeHand[track.RiverIndex] != track.TileId)
                            { _v3TableView.FastForwardMotion(); break; }
                            continue;
                        }
                        int absoluteSeat = PlayerTableV3Mapper.MapRelativeSeatToAbsolute(nextView.Identity.Seat, track.ScreenSeat);
                        PlayerSeatState? river = nextView.Seat(absoluteSeat);
                        if (track.MeldGroup >= 0)
                        {
                            if (river == null || track.MeldGroup >= river.Melds.Count ||
                                !river.Melds[track.MeldGroup].TileIds.Contains(track.TileId))
                            { _v3TableView.FastForwardMotion(); break; }
                            continue;
                        }
                        if (river == null || track.RiverIndex >= river.Discards.Count ||
                            river.Discards[track.RiverIndex].TileId != track.TileId)
                        {
                            _v3TableView.FastForwardMotion();
                            break;
                        }
                    }
                }
            }

            ConfirmedVisibleEvent? visualDiscard = null;
            ConfirmedVisibleEvent? visualOpponentDiscard = null;
            V3MotionPose? visualOpponentDrawStart = null;
            ConfirmedVisibleEvent? visualDraw = null;
            V3MotionPose? reservationSource = null;
            ConfirmedVisibleEvent? visualPublicDraw = null;
            V3MotionPose visualStart = default;
            bool visualMarked = false;
            bool visualDisabled = false;
            var handMotionTiles = new List<uint>();
            var handMotionStarts = new List<V3MotionPose>();
            var handMotionMarked = new List<bool>();
            var handMotionDisabled = new List<bool>();
            bool CaptureConfirmedOwnDiscard(ConfirmedVisibleEvent candidate)
            {
                if (prevView?.Own == null || nextView.Own == null || _v3TableView == null || !candidate.TileId.HasValue)
                    return false;
                var oldSlots = new List<uint>();
                var newSlots = new List<uint>();
                PlayerTableV3Mapper.BuildDisplayedClosedTiles(prevView.Own, IsHandSortEnabled, oldSlots);
                PlayerTableV3Mapper.BuildDisplayedClosedTiles(nextView.Own, IsHandSortEnabled, newSlots);
                if (prevView.Own.DrawnTileId is uint oldDraw) oldSlots.Add(oldDraw);
                if (nextView.Own.DrawnTileId is uint newDraw) newSlots.Add(newDraw);
                if (!V3HandTransition.TryPair(oldSlots, newSlots, candidate.TileId.Value, out int sourceSlot, out int[] sources) ||
                    !_v3TableView.TryCaptureOwnSlot(sourceSlot, out visualStart, out visualMarked, out visualDisabled)) return false;
                for (int i = 0; i < sources.Length; i++)
                {
                    if (!_v3TableView.TryCaptureOwnSlot(sources[i], out V3MotionPose pose, out bool marked, out bool disabled))
                    {
                        handMotionTiles.Clear(); handMotionStarts.Clear(); handMotionMarked.Clear(); handMotionDisabled.Clear();
                        return false;
                    }
                    handMotionTiles.Add(newSlots[i]); handMotionStarts.Add(pose);
                    handMotionMarked.Add(marked); handMotionDisabled.Add(disabled);
                }
                return true;
            }
            V3VisualSource visualSource = V3VisualDispatch.Select(applyOutcome.Accepted, isBaselineTransition,
                hasTypedIncremental, acceptedNewVisualEvents, acceptedNewDifference);
            if (prevView != null && !decisionPreemptedMotion && !nextView.Paused && IsV3TableActive && !AnimationsSuspended && _v3TableView != null)
            {
                if (visualSource == V3VisualSource.TypedEvents && _lastVisibleEventMapping != null)
                {
                    visualDraw = V3ConfirmedDiscard.FindOwnDraw(prevView, nextView, _lastVisibleEventMapping.AnimatedEvents);
                    if (visualDraw == null && nextView.Own?.Decision == null)
                        visualPublicDraw = V3ConfirmedDiscard.FindPublicDraw(prevView, nextView, _lastVisibleEventMapping.AnimatedEvents);
                }
                else if (visualSource == V3VisualSource.Difference && nextView.Own?.DrawnTileId is uint newTile &&
                    nextView.Identity.EventSeq > prevView.Identity.EventSeq)
                {
                    var draw = new ConfirmedVisibleEvent(nextView.Identity.EventSeq, 0, ConfirmedVisibleEventKind.TileDrawn,
                        ConfirmedEventVisibility.Private, nextView.Identity.Seat, nextView.Identity.Seat, newTile);
                    visualDraw = V3ConfirmedDiscard.FindOwnDraw(prevView, nextView, new[] { draw });
                }
            }
            if (visualSource == V3VisualSource.TypedEvents && prevView != null &&
                !nextView.Paused && IsV3TableActive && !AnimationsSuspended &&
                _lastVisibleEventMapping != null && _v3TableView != null)
            {
                visualDiscard = V3ConfirmedDiscard.Find(prevView, nextView, _lastVisibleEventMapping.AnimatedEvents);
                if (visualDiscard != null && !CaptureConfirmedOwnDiscard(visualDiscard))
                    visualDiscard = null;
                if (visualDiscard == null)
                    visualOpponentDiscard = V3ConfirmedDiscard.FindOpponent(prevView, nextView, _lastVisibleEventMapping.AnimatedEvents);
            }
            else if (visualSource == V3VisualSource.Difference && prevView != null &&
                     nextView.Identity.EventSeq > prevView.Identity.EventSeq && !nextView.Paused &&
                     IsV3TableActive && !AnimationsSuspended && _v3TableView != null)
            {
                PlayerSeatState? river = nextView.Seat(nextView.Identity.Seat);
                if (river != null && river.Discards.Count > 0)
                {
                    uint discarded = river.Discards[river.Discards.Count - 1].TileId;
                    var difference = new ConfirmedVisibleEvent(nextView.Identity.EventSeq, 0,
                        ConfirmedVisibleEventKind.TileDiscarded, ConfirmedEventVisibility.Public, -1,
                        nextView.Identity.Seat, discarded);
                    visualDiscard = V3ConfirmedDiscard.Find(prevView, nextView, new[] { difference });
                    if (visualDiscard != null && !CaptureConfirmedOwnDiscard(visualDiscard)) visualDiscard = null;
                }
                if (visualDiscard == null)
                {
                    var differences = new List<ConfirmedVisibleEvent>();
                    for (int seat = 0; seat < 4; seat++)
                    {
                        if (seat == nextView.Identity.Seat) continue;
                        PlayerSeatState? prior = prevView.Seat(seat), updated = nextView.Seat(seat);
                        if (prior != null && updated != null && updated.Discards.Count == prior.Discards.Count + 1)
                            differences.Add(new ConfirmedVisibleEvent(nextView.Identity.EventSeq, 0,
                                ConfirmedVisibleEventKind.TileDiscarded, ConfirmedEventVisibility.Public, -1,
                                seat, updated.Discards[updated.Discards.Count - 1].TileId));
                    }
                    visualOpponentDiscard = V3ConfirmedDiscard.FindOpponent(prevView, nextView, differences);
                }
            }

            if (visualSource == V3VisualSource.TypedEvents && canUsePrivateTransition && visualDraw != null && prevView != null &&
                V3ConfirmedDiscard.IsReservedNormalDraw(prevView, nextView, visualDraw) &&
                _sleeveBloomButton != null && _v3TableView != null &&
                _v3TableView.TryCapturePrivateCard((RectTransform)_sleeveBloomButton.transform, out V3MotionPose reservedPose))
                reservationSource = reservedPose;

            ConfirmedVisibleEvent? latestDiscard = visualDiscard ?? visualOpponentDiscard;
            if (latestDiscard != null)
            {
                _v3LatestDiscardSeat = latestDiscard.Seat;
                _v3LatestDiscardTile = latestDiscard.TileId;
            }
            else if (prevView != null && visualSource != V3VisualSource.None)
            {
                for (int seat = 0; seat < 4; seat++)
                {
                    PlayerSeatState? oldRiver = prevView.Seat(seat), newRiver = nextView.Seat(seat);
                    if (oldRiver != null && newRiver != null && oldRiver.Discards.Count != newRiver.Discards.Count)
                    { _v3LatestDiscardSeat = -1; _v3LatestDiscardTile = null; break; }
                }
            }

            if (visualOpponentDiscard != null && prevView != null && _v3TableView != null)
            {
                PlayerSeatState? river = nextView.Seat(visualOpponentDiscard.Seat);
                int screen = PlayerTableV3Mapper.MapAbsoluteSeatToRelative(nextView.Identity.Seat, visualOpponentDiscard.Seat);
                if (river != null && river.Discards.Count > 0 && river.Discards[river.Discards.Count - 1].Tsumogiri &&
                    _v3TableView.TryCaptureOpponentDraw(screen, out V3MotionPose publicDraw))
                    visualOpponentDrawStart = publicDraw;
            }
            UpdatePublicSeatSplitDrawHints(isBaselineTransition, prevView, nextView, _lastVisibleEventMapping);
            InvalidateArmedV3SlotIfContextChanged(nextView);

            // If authorization lost, reset animation banner and scrub private display
            if (authorizationLost)
            {
                _animationBannerTimer = 0f;
                if (_animationBannerText != null)
                {
                    _animationBannerText.text = string.Empty;
                    _animationBannerText.gameObject.SetActive(false);
                }
                _interactionState.ClearSelection();
                CloseAllCheatDialogs();
                CloseCandidateSelectionPanel();
                _tileMarkSelectedTiles.Clear();
                _selectedBeamHandTile = null;
                _selectedBeamCandidate = null;
                _v3OpponentSlotTracker.Clear();
                _v3TableView?.CloseOpponentBubble();
                ScrubPrivateDisplay();
            }
            else if (state.IsFullBaseline || identityChanged || roundChanged)
            {
                _animationBannerTimer = 0f;
                if (_animationBannerText != null)
                {
                    _animationBannerText.text = string.Empty;
                    _animationBannerText.gameObject.SetActive(false);
                }

                if (isBaselineTransition || identityChanged || roundChanged)
                {
                    _v3TableView?.CloseWall();
                    _v3TableView?.CloseOpponentBubble();
                }

                if (!duplicateConfirmedBaseline)
                {
                    _interactionState.ClearSelection();
                    if (identityChanged || roundChanged)
                    {
                        _v3OpponentSlotTracker.Clear();
                        CloseAllCheatDialogs();
                        CloseCandidateSelectionPanel();
                        _tileMarkSelectedTiles.Clear();
                        _selectedBeamHandTile = null;
                        _selectedBeamCandidate = null;
                    }
                }
            }

            // Decision context / controlEpoch / ownerEpoch change detection:
            ulong? currentEpoch = nextView.Own?.Decision?.ControlEpoch;
            string? currentDecisionId = nextView.Own?.Decision?.DecisionId;
            string currentRoundId = nextView.Identity.RoundId;
            ulong currentOwnerEpoch = nextView.Identity.OwnerEpoch;

            bool decisionContextChanged = _lastDecisionId != null && !string.Equals(_lastDecisionId, currentDecisionId, StringComparison.Ordinal);
            bool controlEpochChanged = _lastControlEpoch.HasValue && currentEpoch.HasValue && _lastControlEpoch.Value != currentEpoch.Value;
            bool roundContextChanged = _lastRoundId != null && !string.Equals(_lastRoundId, currentRoundId, StringComparison.Ordinal);
            bool ownerEpochChanged = _lastOwnerEpoch.HasValue && _lastOwnerEpoch.Value != currentOwnerEpoch;

            // Action decision & TileMark lifecycle:
            bool decisionInvalidated = authorizationLost ||
                                       roundContextChanged ||
                                       identityChanged ||
                                       decisionContextChanged ||
                                       controlEpochChanged ||
                                       ownerEpochChanged ||
                                       nextView.Own?.Decision == null;

            if (decisionInvalidated)
            {
                _riichiDeclarationMode = false;
                ResetLiteDoubleClick();
                CloseCandidateSelectionPanel();
                _presentedActionOptions.Clear();
            }

            if (roundContextChanged)
            {
                _sleeveBeforeDraw = false;
                _riichiDeclarationMode = false;
                ResetLiteDoubleClick();
                for (int s = 0; s < 4; s++) _publicSeatSplitDrawHints[s] = null;
                if (nextView.Board.Phase is not (PlayerGamePhase.RoundEnd or PlayerGamePhase.MatchEnd))
                {
                    _automaticSettlementRoundId = null;
                }
            }

            bool tileMarkInvalidated = decisionInvalidated;
            if (tileMarkInvalidated)
            {
                _tileMarkSelectedTiles.Clear();
                _tileMarkSelectionEpoch = null;
                _tileMarkSelectionDecisionId = null;
                _tileMarkSelectionRoundId = null;
                if (_tileMarkDialog != null && _tileMarkDialog.activeInHierarchy)
                {
                    CloseTileMarkDialog();
                }
            }

            // Sleeve Bloom offer lifecycle:
            var currentSleeve = nextView.Own?.Cheat?.ImmediateSleeveBloom ?? nextView.Own?.Cheat?.OffTurnSleeveBloom;
            string? newSleeveOfferId = currentSleeve?.OfferId;
            if (_sleeveMotionReceipt != null && currentSleeve != null &&
                !string.Equals(_sleeveMotionReceipt.OfferId, currentSleeve.OfferId, StringComparison.Ordinal)) _sleeveMotionReceipt = null;
            bool sleeveOfferExpired = currentSleeve != null && currentSleeve.HasDeadline &&
                (currentSleeve.Countdown == null || currentSleeve.Countdown.IsExpired(_clientClock.MonotonicMilliseconds));
            bool sleeveOfferInvalidated = authorizationLost ||
                                          roundContextChanged ||
                                          identityChanged ||
                                          controlEpochChanged ||
                                          ownerEpochChanged ||
                                          currentSleeve == null ||
                                          sleeveOfferExpired ||
                                          (_currentSleeveOfferId != null && !string.Equals(_currentSleeveOfferId, newSleeveOfferId, StringComparison.Ordinal));

            if (sleeveOfferInvalidated)
            {
                ClearSubmittedSleeveLatch();
                if (_sleeveBloomDialog != null && _sleeveBloomDialog.activeInHierarchy)
                {
                    CloseSleeveBloomDialog();
                }
            }
            _currentSleeveOfferId = sleeveOfferInvalidated ? null : newSleeveOfferId;

            // Beam Swap offer lifecycle:
            var currentBeam = nextView.Own?.Cheat?.BeamSwap;
            if (_beamMotionReceipt != null && currentBeam != null &&
                !string.Equals(_beamMotionReceipt.OfferId, currentBeam.OfferId, StringComparison.Ordinal)) _beamMotionReceipt = null;
            string? newBeamOfferId = currentBeam?.OfferId;
            bool beamOfferExpired = currentBeam != null && currentBeam.HasDeadline &&
                (currentBeam.Countdown == null || currentBeam.Countdown.IsExpired(_clientClock.MonotonicMilliseconds));
            bool beamOfferInvalidated = authorizationLost ||
                                        roundContextChanged ||
                                        identityChanged ||
                                        controlEpochChanged ||
                                        ownerEpochChanged ||
                                        currentBeam == null ||
                                        beamOfferExpired ||
                                        (_currentBeamOfferId != null && !string.Equals(_currentBeamOfferId, newBeamOfferId, StringComparison.Ordinal));

            if (beamOfferInvalidated)
            {
                if (authorizationLost || roundContextChanged || identityChanged || controlEpochChanged || ownerEpochChanged || currentBeam == null)
                    _v3OpenedBeamOfferId = null;
                _selectedBeamHandTile = null;
                _selectedBeamCandidate = null;
                if (IsBeamChoiceOpen)
                {
                    CloseBeamSwapDialog();
                }
            }
            _currentBeamOfferId = beamOfferInvalidated ? null : newBeamOfferId;

            _lastDecisionId = currentDecisionId;
            _lastControlEpoch = currentEpoch;
            _lastRoundId = currentRoundId;
            _lastOwnerEpoch = currentOwnerEpoch;

            // Reconcile pending commands against session receipts
            ReconcilePendingCommands(state);

            _latestView = nextView;
            _latestSessionView = state;
            _latestViewAcceptanceSequence = state.AcceptanceSequence;
            _responseFadeAllowed = !isBaselineTransition && !authorizationLost;
            _responseWasWindow = prevView?.Board.Phase == PlayerGamePhase.ResponseWindow;
            _allowSleeveReveal = !isBaselineTransition && !authorizationLost && !nextView.Paused &&
                nextView.Own?.Control != null && !nextView.Own.Control.ControlledByComputer;
            // A fresh authority proves the dealer's extra tile even when a decision
            // already exists and therefore suppresses the opening animation.
            if (opening != null && state.State == TableConnectionState.Ready && opening.AllowsOpeningFacts(nextView, true))
                _publicSeatSplitDrawHints[nextView.Board.DealerSeat] = true;
            RenderView(nextView);
            if (opening != null && !AnimationsSuspended && !_sessionViewDetachedForLifecycle &&
                state.State == TableConnectionState.Ready && IsV3TableActive && opening.Allows(nextView))
            {
                if (_v3TableView?.BeginOpeningPresentation(nextView.Own!.ClosedTiles) == true) _activeOpeningGrant = opening;
            }
            _allowSleeveReveal = false;
            if (!authorizationLost && !controlEpochChanged && !ownerEpochChanged &&
                !nextView.Paused && !AnimationsSuspended && IsV3TableActive && _v3TableView != null)
            {
                IReadOnlyList<uint> expiringMarks = isBaselineTransition
                    ? V3ConfirmedMarkExpiry.FindTerminal(nextView)
                    : V3ConfirmedMarkExpiry.Find(prevView, nextView, false);
                if (expiringMarks.Count > 0) _v3TableView.BeginConfirmedMarkExpiry(expiringMarks, !isBaselineTransition);
            }
            TryStartMarkMotion();
            TryStartCheatFeeFlash();
            TryStartBeamMotion();
            TryStartSleeveMotion();
            _responseFadeAllowed = false;
            _responseWasWindow = false;
            if (IsRejectedConsequence(visualDiscard)) visualDiscard = null;
            if (IsRejectedConsequence(visualOpponentDiscard)) visualOpponentDiscard = null;
            if (IsRejectedConsequence(visualDraw)) visualDraw = null;
            if (IsRejectedConsequence(visualPublicDraw)) visualPublicDraw = null;
            if (IsRejectedConsequence(ownCallRinshan)) ownCallRinshan = null;
            if (IsRejectedConsequence(addedCallRinshan)) addedCallRinshan = null;
            publicCalls.RemoveAll(call => IsRejectedConsequence(call.ev));
            opponentAddedCalls.RemoveAll(call => IsRejectedConsequence(call.ev));
            if (IsRejectedConsequence(ownCall)) ownCall = null;
            if (IsRejectedConsequence(addedCall)) addedCall = null;
            if (_lastVisibleEventMapping != null)
                visualDoraIndices.RemoveAll(dora => _lastVisibleEventMapping.AnimatedEvents.Any(ev =>
                    ev.EventSeq == dora.seq && ev.EventOrdinal == dora.ordinal && IsRejectedConsequence(ev)));
            bool kanMotionStarted = false;
            ConfirmedVisibleEvent? kanRinshan = ownCallRinshan ?? addedCallRinshan;
            var timeline = new List<V3ConfirmedAction>();
            if (ownCall != null) timeline.Add(new V3ConfirmedAction(V3ConfirmedActionKind.OwnCall, ownCall.EventSeq, ownCall.EventOrdinal, 0, ownCallGroup, 0));
            if (addedCall != null) timeline.Add(new V3ConfirmedAction(V3ConfirmedActionKind.OwnAddedKan, addedCall.EventSeq, addedCall.EventOrdinal, addedSeat, addedGroup, 0));
            for (int i = 0; i < publicCalls.Count; i++) { var x = publicCalls[i]; timeline.Add(new V3ConfirmedAction(V3ConfirmedActionKind.PublicCall, x.ev.EventSeq, x.ev.EventOrdinal, x.seat, x.group, i)); }
            for (int i = 0; i < publicClosedKans.Count; i++) { var x = publicClosedKans[i]; timeline.Add(new V3ConfirmedAction(V3ConfirmedActionKind.ClosedKan, x.seq, x.ordinal, x.seat, x.group, i)); }
            for (int i = 0; i < opponentAddedCalls.Count; i++) { var x = opponentAddedCalls[i]; timeline.Add(new V3ConfirmedAction(V3ConfirmedActionKind.OpponentAddedKan, x.ev.EventSeq, x.ev.EventOrdinal, x.seat, x.group, i)); }
            for (int i = 0; i < visualDoraIndices.Count; i++) { var x = visualDoraIndices[i]; timeline.Add(new V3ConfirmedAction(V3ConfirmedActionKind.Dora, x.seq, x.ordinal, -1, x.index, i)); }
            if (kanRinshan?.TileId != null) timeline.Add(new V3ConfirmedAction(V3ConfirmedActionKind.OwnDraw, kanRinshan.EventSeq, kanRinshan.EventOrdinal, 0, -1, 1));
            if (visualDraw?.TileId != null && !reservationSource.HasValue && (kanRinshan == null || visualDraw.EventSeq != kanRinshan.EventSeq || visualDraw.EventOrdinal != kanRinshan.EventOrdinal))
                timeline.Add(new V3ConfirmedAction(V3ConfirmedActionKind.OwnDraw, visualDraw.EventSeq, visualDraw.EventOrdinal, 0, -1, 0));
            if (visualOpponentDiscard?.TileId != null && nextView.Own?.Decision == null)
                timeline.Add(new V3ConfirmedAction(V3ConfirmedActionKind.OpponentDiscard, visualOpponentDiscard.EventSeq, visualOpponentDiscard.EventOrdinal,
                    PlayerTableV3Mapper.MapAbsoluteSeatToRelative(nextView.Identity.Seat, visualOpponentDiscard.Seat), -1, 0));
            if (visualDiscard?.TileId != null && nextView.Own?.Decision == null)
                timeline.Add(new V3ConfirmedAction(V3ConfirmedActionKind.OwnDiscard, visualDiscard.EventSeq, visualDiscard.EventOrdinal, 0, -1, 0));
            if (timeline.Count > 0 && _v3TableView != null)
            {
                if (ownCall != null && _v3TableView.PublicCallDiagnostic != null)
                    _v3TableView.ReportPublicCallInspection(ownCall.EventSeq, ownCall.EventOrdinal, 0,
                        "timeline=" + string.Join("|", timeline.Select(item => item.Kind + "/" + item.Sequence + "/" + item.Ordinal)) +
                        ":ordered=" + string.Join("|", V3ConfirmedTimeline.Order(timeline).Select(item => item.Kind + "/" + item.Sequence + "/" + item.Ordinal)));
                foreach (var action in V3ConfirmedTimeline.Order(timeline))
                {
                    switch (action.Kind)
                    {
                        case V3ConfirmedActionKind.OwnCall:
                            kanMotionStarted = _v3TableView.BeginConfirmedOwnCall(ownCall!.EventSeq, ownCall.EventOrdinal,
                                ownCall.Kind == ConfirmedVisibleEventKind.PonDeclared ? V3MotionKind.Pon : ownCall.Kind == ConfirmedVisibleEventKind.KanDeclared ? V3MotionKind.Kan : V3MotionKind.Chi,
                                ownCallGroup, callTiles, callTiles.Select(TileFaceMapper.ToV3FaceIndex).ToArray(), callStarts, callMarks,
                                callRemaining, callRemaining.Select(TileFaceMapper.ToV3FaceIndex).ToArray(), callRemainingStarts, callRemainingMarks, callRemainingDisabled, ownClosedKan, ownCallRinshan != null);
                            break;
                        case V3ConfirmedActionKind.OwnAddedKan:
                            kanMotionStarted = _v3TableView.BeginConfirmedAddedKan(addedCall!.EventSeq, addedCall.EventOrdinal, addedSeat, addedGroup,
                                addedTile, TileFaceMapper.ToV3FaceIndex(addedTile), addedStart, addedMarked, callRemaining,
                                callRemaining.Select(TileFaceMapper.ToV3FaceIndex).ToArray(), callRemainingStarts, callRemainingMarks, callRemainingDisabled, addedCallRinshan != null);
                            break;
                        case V3ConfirmedActionKind.PublicCall:
                            var call = publicCalls[action.Index];
                            _v3TableView.BeginConfirmedPublicCall(call.ev.EventSeq, call.ev.EventOrdinal,
                                call.ev.Kind == ConfirmedVisibleEventKind.PonDeclared ? V3MotionKind.Pon : call.ev.Kind == ConfirmedVisibleEventKind.KanDeclared ? V3MotionKind.Kan : V3MotionKind.Chi,
                                call.seat, call.group, call.slot, call.tiles, call.tiles.Select(TileFaceMapper.ToV3FaceIndex).ToArray(), call.start, call.marked, call.source);
                            break;
                        case V3ConfirmedActionKind.ClosedKan:
                            var closed = publicClosedKans[action.Index];
                            _v3TableView.BeginConfirmedPublicClosedKan(closed.seq, closed.ordinal, closed.seat, closed.group);
                            break;
                        case V3ConfirmedActionKind.OpponentAddedKan:
                            var added = opponentAddedCalls[action.Index];
                            _v3TableView.ReportPlannedPublicCall(added.ev.EventSeq, added.ev.EventOrdinal, added.seat, "added-kan");
                            if (!_v3TableView.BeginConfirmedAddedKan(added.ev.EventSeq, added.ev.EventOrdinal, added.seat, added.group,
                                added.tile, TileFaceMapper.ToV3FaceIndex(added.tile), added.start, added.marked,
                                Array.Empty<uint>(), Array.Empty<int>(), Array.Empty<V3MotionPose>(), Array.Empty<bool>(), Array.Empty<bool>()))
                                _v3TableView.ReportRejectedPublicCall(added.ev.EventSeq, added.ev.EventOrdinal, added.seat, "added-kan-inapplicable");
                            break;
                        case V3ConfirmedActionKind.Dora:
                            var dora = visualDoraIndices[action.Index];
                            _v3TableView.ReportPlannedPublicCall(dora.seq, dora.ordinal, -1, "dora");
                            _v3TableView.BeginOrderedDoraReveal(dora.seq, dora.ordinal, dora.index);
                            break;
                        case V3ConfirmedActionKind.OwnDraw:
                            var draw = action.Index == 1 ? kanRinshan : visualDraw;
                            if (draw?.TileId is uint drawId && (action.Index == 0 || kanMotionStarted))
                                _v3TableView.BeginConfirmedOwnDraw(drawId, draw.EventSeq, draw.EventOrdinal, TileFaceMapper.ToV3FaceIndex(drawId), draw.Kind == ConfirmedVisibleEventKind.RinshanDraw);
                            break;
                        case V3ConfirmedActionKind.OpponentDiscard:
                            _v3TableView.ReportPlannedPublicCall(visualOpponentDiscard!.EventSeq, visualOpponentDiscard.EventOrdinal, action.Seat, "discard");
                            _v3TableView.BeginConfirmedOpponentDiscard(visualOpponentDiscard.TileId!.Value, visualOpponentDiscard.EventSeq,
                                visualOpponentDiscard.EventOrdinal, action.Seat, TileFaceMapper.ToV3FaceIndex(visualOpponentDiscard.TileId.Value), visualOpponentDrawStart);
                            break;
                        case V3ConfirmedActionKind.OwnDiscard:
                            _v3TableView.BeginOrderedOwnDiscard(visualDiscard!.TileId!.Value, visualDiscard.EventSeq, visualDiscard.EventOrdinal,
                                TileFaceMapper.ToV3FaceIndex(visualDiscard.TileId.Value), visualStart, visualMarked, visualDisabled,
                                handMotionTiles, handMotionStarts, handMotionMarked, handMotionDisabled);
                            break;
                    }
                }
            }

            else if (ownCall == null && addedCall == null && visualDiscard != null && nextView.Own?.Decision == null && IsV3TableActive && _v3TableView != null &&
                _v3TableView.BeginConfirmedDiscard(visualDiscard.TileId!.Value, visualDiscard.EventSeq,
                    visualDiscard.EventOrdinal, TileFaceMapper.ToV3FaceIndex(visualDiscard.TileId.Value), visualStart, visualMarked, visualDisabled))
            {
                for (int i = 0; i < handMotionTiles.Count; i++)
                    _v3TableView.BeginConfirmedHandReorder(handMotionTiles[i], visualDiscard.EventSeq, visualDiscard.EventOrdinal,
                        i, TileFaceMapper.ToV3FaceIndex(handMotionTiles[i]), handMotionStarts[i], handMotionMarked[i], handMotionDisabled[i]);
            }
            else if (ownCall == null && addedCall == null && visualOpponentDiscard != null && nextView.Own?.Decision == null && IsV3TableActive && _v3TableView != null)
            {
                int screenSeat = PlayerTableV3Mapper.MapAbsoluteSeatToRelative(nextView.Identity.Seat, visualOpponentDiscard.Seat);
                _v3TableView.ReportPlannedPublicCall(visualOpponentDiscard.EventSeq, visualOpponentDiscard.EventOrdinal, screenSeat, "discard");
                _v3TableView.BeginConfirmedOpponentDiscard(visualOpponentDiscard.TileId!.Value, visualOpponentDiscard.EventSeq,
                    visualOpponentDiscard.EventOrdinal, screenSeat, TileFaceMapper.ToV3FaceIndex(visualOpponentDiscard.TileId.Value), visualOpponentDrawStart);
            }
            else if (ownCall == null && addedCall == null && visualDraw != null && IsV3TableActive && _v3TableView != null)
            {
                uint drawId = visualDraw.TileId!.Value;
                int drawFace = TileFaceMapper.ToV3FaceIndex(drawId);
                if (!reservationSource.HasValue || !_v3TableView.BeginConfirmedSleeveDelivery(drawId, visualDraw.EventSeq, drawFace, reservationSource.Value, false))
                    _v3TableView.BeginConfirmedOwnDraw(drawId, visualDraw.EventSeq, visualDraw.EventOrdinal, drawFace,
                        visualDraw.Kind == ConfirmedVisibleEventKind.RinshanDraw);
            }
            else if (ownCall == null && addedCall == null && visualPublicDraw != null && IsV3TableActive && _v3TableView != null)
                _v3TableView.BeginConfirmedPublicDraw(PlayerTableV3Mapper.MapAbsoluteSeatToRelative(nextView.Identity.Seat, visualPublicDraw.Seat));
            if (visualRiichiSeat >= 0) _v3TableView?.BeginConfirmedRiichiStick(visualRiichiSeat);
            if (!isBaselineTransition && !authorizationLost && hasTypedIncremental && prevView != null &&
                _lastVisibleEventMapping != null && _v3TableView != null && IsV3TableActive && !nextView.Paused && !AnimationsSuspended)
            {
                var declarations = new List<(V3DeclarationEffect kind, ulong seq, uint ordinal, int seat)>();
                bool winHighlighted = false;
                foreach (ConfirmedVisibleEvent ev in _lastVisibleEventMapping.AnimatedEvents)
                {
                    if (!acceptedNewVisualEvents || ev.Seat < 0 || ev.Seat > 3 || ev.EventSeq <= prevView.Identity.EventSeq || ev.EventSeq > nextView.Identity.EventSeq) continue;
                    if (rejectedClaimEvents.Contains((ev.EventSeq, ev.EventOrdinal)) || IsRejectedConsequence(ev)) continue;
                    V3DeclarationEffect? effect = null;
                    PlayerSeatState? beforeSeat = prevView.Seat(ev.Seat), afterSeat = nextView.Seat(ev.Seat);
                    if (ev.Kind == ConfirmedVisibleEventKind.RiichiDeclared && beforeSeat != null && afterSeat != null &&
                        beforeSeat.HasPublicData && afterSeat.HasPublicData && !beforeSeat.Riichi && afterSeat.Riichi)
                        effect = V3DeclarationEffect.Riichi;
                    else if ((ev.Kind == ConfirmedVisibleEventKind.ChiDeclared || ev.Kind == ConfirmedVisibleEventKind.PonDeclared || ev.Kind == ConfirmedVisibleEventKind.KanDeclared) &&
                        beforeSeat != null && afterSeat != null && beforeSeat.HasPublicData && afterSeat.HasPublicData)
                    {
                        for (int meldIndex = 0; meldIndex < afterSeat.Melds.Count; meldIndex++)
                        {
                            PlayerMeldState meld = afterSeat.Melds[meldIndex];
                            int relativeSeat = PlayerTableV3Mapper.MapAbsoluteSeatToRelative(nextView.Identity.Seat, ev.Seat);
                            if (ev.Seat != nextView.Identity.Seat && ambiguousPublicTargets.Contains((relativeSeat, meldIndex))) continue;
                            if (ev.Seat != nextView.Identity.Seat && ev.KanType == ProtocolMeldType.AddedKan && ambiguousAddedTargets.Contains((relativeSeat, meldIndex))) continue;
                            if (ev.KanType == ProtocolMeldType.AddedKan && (ev.Seat == nextView.Identity.Seat
                                ? addedCall == null || addedCall.EventSeq != ev.EventSeq || addedCall.EventOrdinal != ev.EventOrdinal
                                : !opponentAddedCalls.Any(item => item.seat == relativeSeat && item.group == meldIndex && item.ev.EventSeq == ev.EventSeq && item.ev.EventOrdinal == ev.EventOrdinal))) continue;
                            if (!ConfirmedCallMatchesMeld(ev, meld) ||
                                ((ev.Kind == ConfirmedVisibleEventKind.ChiDeclared || ev.Kind == ConfirmedVisibleEventKind.PonDeclared) && ev.SourceSeat != meld.FromSeat) ||
                                beforeSeat.Melds.Any(old => old.EntityKey == meld.EntityKey)) continue;
                            effect = ev.Kind == ConfirmedVisibleEventKind.ChiDeclared ? V3DeclarationEffect.Chi :
                                ev.Kind == ConfirmedVisibleEventKind.PonDeclared ? V3DeclarationEffect.Pon : V3DeclarationEffect.Kan;
                            break;
                        }
                    }
                    else if ((nextView.Board.Phase == PlayerGamePhase.RoundEnd || nextView.Board.Phase == PlayerGamePhase.MatchEnd) &&
                        prevView.Board.Phase != PlayerGamePhase.RoundEnd && prevView.Board.Phase != PlayerGamePhase.MatchEnd && ev.TileId.HasValue)
                    {
                        if (ev.Kind == ConfirmedVisibleEventKind.TsumoWin) effect = V3DeclarationEffect.Tsumo;
                        else if (ev.Kind == ConfirmedVisibleEventKind.RonWin && ev.SourceSeat >= 0 && ev.SourceSeat <= 3 && ev.SourceSeat != ev.Seat)
                            effect = V3DeclarationEffect.Ron;
                    }
                    if (effect.HasValue)
                    {
                        declarations.Add((effect.Value, ev.EventSeq, ev.EventOrdinal,
                            PlayerTableV3Mapper.MapAbsoluteSeatToRelative(nextView.Identity.Seat, ev.Seat)));
                        if (!winHighlighted && (effect.Value == V3DeclarationEffect.Ron || effect.Value == V3DeclarationEffect.Tsumo))
                        {
                            int sourceScreen = -1, riverIndex = -1, ownSourceSlot = -1;
                            if (effect.Value == V3DeclarationEffect.Ron && ev.SourceSeat >= 0 && ev.SourceSeat <= 3)
                                sourceScreen = PlayerTableV3Mapper.MapAbsoluteSeatToRelative(nextView.Identity.Seat, ev.SourceSeat);
                            if (effect.Value == V3DeclarationEffect.Ron && !ev.IsChankan && ev.SourceSeat >= 0 && ev.TileId.HasValue)
                            {
                                PlayerSeatState? sourceSeat = nextView.Seat(ev.SourceSeat); int matches = 0;
                                if (sourceSeat != null)
                                    for (int i = 0; i < sourceSeat.Discards.Count; i++)
                                        if (sourceSeat.Discards[i].TileId == ev.TileId.Value) { riverIndex = i; matches++; }
                                if (matches != 1) riverIndex = -1;
                            }
                            if (effect.Value == V3DeclarationEffect.Ron && ev.IsChankan && ev.SourceSeat == nextView.Identity.Seat &&
                                ev.TileId.HasValue && canUsePrivateTransition && nextView.Own != null)
                            {
                                var hand = new List<uint>();
                                PlayerTableV3Mapper.BuildDisplayedClosedTiles(nextView.Own, IsHandSortEnabled, hand);
                                if (nextView.Own.DrawnTileId is uint drawn) hand.Add(drawn);
                                int matches = 0;
                                for (int i = 0; i < hand.Count; i++) if (hand[i] == ev.TileId.Value) { ownSourceSlot = i; matches++; }
                                if (matches != 1) ownSourceSlot = -1;
                            }
                            _v3TableView.BeginConfirmedWinHighlight(PlayerTableV3Mapper.MapAbsoluteSeatToRelative(nextView.Identity.Seat, ev.Seat),
                                sourceScreen, riverIndex, effect.Value == V3DeclarationEffect.Tsumo, ownSourceSlot);
                            winHighlighted = true;
                        }
                    }
                }
                foreach (var closed in publicClosedKans)
                    declarations.Add((V3DeclarationEffect.Kan, closed.seq, closed.ordinal, closed.seat));
                declarations.Sort((a, b) => { int c = a.seq.CompareTo(b.seq); return c != 0 ? c : a.ordinal.CompareTo(b.ordinal); });
                foreach (var item in declarations) _v3TableView.BeginConfirmedDeclaration(item.kind, item.seq, item.ordinal, item.seat);
            }
        }

        private void ReconcilePendingCommands(SessionViewState state)
        {
            if (_interactionState.Pending == null || state.PendingCommands == null) return;

            string pendingReqId = _interactionState.Pending.Intent.Command.RequestId.Value;
            for (int i = 0; i < state.PendingCommands.Count; i++)
            {
                var cmd = state.PendingCommands[i];
                if (string.Equals(cmd.RequestId, pendingReqId, StringComparison.Ordinal))
                {
                    if (cmd.LastReceipt.HasValue)
                    {
                        switch (cmd.LastReceipt.Value)
                        {
                            case Mahjong.Contracts.ReceiptStatus.Applied:
                                _interactionState.ApplyClientOutcome(TablePendingOutcome.Applied);
                                break;
                            case Mahjong.Contracts.ReceiptStatus.Recorded:
                                _interactionState.ApplyClientOutcome(TablePendingOutcome.Recorded);
                                break;
                            case Mahjong.Contracts.ReceiptStatus.Rejected:
                                ClearSubmittedSleeveLatchIfRequest(pendingReqId);
                                _interactionState.ApplyClientOutcome(TablePendingOutcome.Rejected);
                                break;
                            case Mahjong.Contracts.ReceiptStatus.Unknown:
                                _interactionState.ApplyClientOutcome(TablePendingOutcome.Unknown);
                                break;
                        }
                    }
                    else if (cmd.NeedsReconciliation)
                    {
                        _interactionState.ApplyClientOutcome(TablePendingOutcome.Unknown);
                    }
                    break;
                }
            }
        }

        private void RenderView(PlayerTableViewState view)
        {
            if ((LocalLiteRunContext.Enabled || _localLitePresentationRequested) && _v3TableView == null)
            {
                EnsureLocalLiteV3Setup();
            }
            ApplyTableUiMode();

            RenderHeader(view);
            RenderOwnHand(view);
            if (!IsV3TableActive)
            {
                RenderSeats(view);
            }
            RenderActionButtons(view);
            RenderCheats(view);
            RenderControl(view);
            RenderSettlementNavigation(view);
            if (_wallTextSuppressed) ApplyWallOverlaySuppression();
        }

        private void RenderHeader(PlayerTableViewState view)
        {
            if (_sessionInfoText != null)
            {
                string roleStr = view.Identity.Role switch
                {
                    PlayerTableRole.Player => $"座位 {view.Identity.Seat} (本席)",
                    PlayerTableRole.Spectator => "观战视角",
                    _ => "大厅/未知"
                };
                string authStr = view.Identity.IsPrivateAuthorized ? "已授权" : "公开流";
            bool lite = LocalLiteRunContext.Enabled;
                _sessionInfoText.text = lite
                ? $"G2 Local Lite v{Application.version} | case:{LocalLiteRunContext.CurrentCaseId} | stage:{LocalLiteRunContext.CurrentStage} | seat:{view.Identity.Seat}"
                    : $"{roleStr} | {authStr}";
            }

            if (_roundStatusText != null)
            {
                string wind = TileTextHelper.FormatWind((int)view.Board.RoundWind);
                _roundStatusText.text = $"{wind}{view.Board.RoundNumber}局 {view.Board.Honba}本场 (立直棒:{view.Board.RiichiSticks})";
            }

            if (_wallRemainingText != null)
            {
                _wallRemainingText.text = $"牌山余牌: {view.Board.WallRemaining}张";
            }

            if (_doraIndicatorsText != null)
            {
                _doraIndicatorsText.text = $"宝牌指示: {TileTextHelper.FormatTileList(view.Board.DoraIndicators)}";
            }

            if (_lastDiscardText != null)
            {
                if (view.Board.LastDiscard != null)
                {
                    _lastDiscardText.text = $"最新出牌: {TileTextHelper.FormatTile(view.Board.LastDiscard.TileId)}";
                }
                else
                {
                    _lastDiscardText.text = "最新出牌: 无";
                }
            }
        }

        private void RenderSeats(PlayerTableViewState view)
        {
            if (_seatViews == null) return;
            for (int i = 0; i < _seatViews.Length; i++)
            {
                if (_seatViews[i] == null) continue;
                if (i < view.Seats.Count)
                {
                    _seatViews[i].RenderSeat(view.Seats[i], view, view.Own != null && view.Identity.Seat == i);
                }
                else
                {
                    _seatViews[i].Clear();
                }
            }
        }

        public bool IsHandSortEnabled =>
            (LocalLiteRunContext.Enabled || _localLitePresentationRequested) && _autoSortHand;

        private void UpdateDisplayedClosedTiles(PlayerTableViewState view)
        {
            if (view.Identity.IsPrivateAuthorized && view.Own != null)
            {
                PlayerTableV3Mapper.BuildDisplayedClosedTiles(view.Own, IsHandSortEnabled, _displayedClosedTiles);
            }
            else
            {
                _displayedClosedTiles.Clear();
            }
        }

        private void HideLegacyOwnHand()
        {
            if (_ownHandPanelRoot != null) _ownHandPanelRoot.SetActive(false);
            if (_handTileButtons != null)
            {
                for (int i = 0; i < _handTileButtons.Length; i++)
                {
                    if (_handTileButtons[i] != null)
                    {
                        TileFaceSprites.Hide(_handTileButtons[i].transform);
                        _handTileButtons[i].gameObject.SetActive(false);
                    }
                    if (_handTileMarkBadges != null && i < _handTileMarkBadges.Length && _handTileMarkBadges[i] != null)
                        _handTileMarkBadges[i].SetActive(false);
                    if (_handTileTexts != null && i < _handTileTexts.Length && _handTileTexts[i] != null)
                        _handTileTexts[i].text = string.Empty;
                }
            }
            if (_drawnTileButton != null)
            {
                TileFaceSprites.Hide(_drawnTileButton.transform);
                _drawnTileButton.gameObject.SetActive(false);
            }
            if (_drawnTileText != null) _drawnTileText.text = string.Empty;
            if (_drawnTileMarkBadge != null) _drawnTileMarkBadge.SetActive(false);
        }

        private void SyncV3TableState(PlayerTableViewState view)
        {
            if (_v3TableView == null) return;
            if (_v3BeamActive && !string.Equals(_v3BeamBindingKey, BeamSwapPresentationPolicy.BindingKey(view), StringComparison.Ordinal))
            {
                _v3BeamActive = false;
                _v3OpenedBeamOfferId = null;
                _selectedBeamHandTile = null;
                _selectedBeamCandidate = null;
                _v3TableView.CloseWall();
                _v3TableView.SetWallOfferStatus(false, string.Empty, false, false);
            }
            PlayerBeamSwapState? currentOffer = view.Own?.Cheat?.BeamSwap;
            if (_selectedBeamCandidate != null && !PlayerTableV3Mapper.IsBeamCandidateSelectable(view.Own, view.Board, _selectedBeamCandidate))
                _selectedBeamCandidate = null;
            if (_selectedBeamHandTile.HasValue && (currentOffer == null ||
                !currentOffer.SelectableHandTileIds.Contains(_selectedBeamHandTile.Value)))
                _selectedBeamHandTile = null;
            V3TableRenderState state = PlayerTableV3Mapper.Map(
                view,
                _v3Resources?.DefaultAppearance,
                IsHandSortEnabled,
                _publicSeatSplitDrawHints,
                _v3OpponentSlotTracker,
                _v3BeamActive && CanUseV3Beam(view, _currentBeamOfferId),
                _clientClock.MonotonicMilliseconds);

            if (LocalLiteRunContext.Enabled)
                state.RoundName = PlayerTableV3Mapper.FormatLocalLiteRoundName(view.Board.RoundWind, view.Board.RoundNumber);

            if (state.LatestDiscardSeat < 0 && _v3LatestDiscardTile.HasValue && _v3LatestDiscardSeat >= 0)
            {
                PlayerSeatState? river = view.Seat(_v3LatestDiscardSeat);
                if (river != null && river.Discards.Count > 0 && river.Discards[river.Discards.Count - 1].TileId == _v3LatestDiscardTile.Value)
                {
                    state.LatestDiscardSeat = PlayerTableV3Mapper.MapAbsoluteSeatToRelative(PlayerTableV3Mapper.ResolveOwnSeat(view), _v3LatestDiscardSeat);
                    state.LatestDiscardIndex = river.Discards.Count - 1;
                }
            }

            bool beamVisible = _v3BeamActive && CanUseV3Beam(view, _currentBeamOfferId);
            state.HasWallOffer = beamVisible;
            if (beamVisible) state.WallOfferId = currentOffer?.OfferId ?? string.Empty;
            ComputeWallModeAction(view, beamVisible, out bool canWallMode, out string wallModeLabel);
            state.WallCanModeAction = canWallMode;
            state.WallModeActionLabel = wallModeLabel;
            state.WallSelectionKey = (_selectedBeamHandTile.HasValue ? _selectedBeamHandTile.Value.ToString() : "-") + "|" +
                (_selectedBeamCandidate == null ? "-" : _selectedBeamCandidate.SlotKind + "/" + _selectedBeamCandidate.SlotIndex + "/" +
                 _selectedBeamCandidate.CandidateId + "/" + (_selectedBeamCandidate.TileId.HasValue ? _selectedBeamCandidate.TileId.Value.ToString() : "?"));

            foreach (V3WallSlot slot in state.WallSlots)
            {
                if (_selectedBeamCandidate != null && (int)_selectedBeamCandidate.SlotKind == slot.Kind &&
                    _selectedBeamCandidate.SlotIndex == (uint)slot.Index &&
                    string.Equals(_selectedBeamCandidate.CandidateId, slot.CandidateId, StringComparison.Ordinal) && slot.Selectable)
                    slot.Selected = true;
            }

            if (AnimationsSuspended || _sessionViewDetachedForLifecycle)
            {
                state.HasLocalWallPositions = false;
                state.WallSlots.Clear();
            }

            if (view.Identity.IsPrivateAuthorized && view.Own != null)
            {
                PlayerOwnState own = view.Own;
                bool tileMarkOpen = _tileMarkDialog != null && _tileMarkDialog.activeSelf;
                bool beamSwapOpen = IsBeamChoiceOpen;
                bool decisionExpired = IsCurrentDecisionExpired(view);

                bool humanControl = own.Control != null && !own.Control.ControlledByComputer;
                bool canInteract = !view.Paused &&
                                   !AnimationsSuspended &&
                                   UiInputLifecycle.Instance.AcceptingInput &&
                                   humanControl &&
                                   !HasPendingControl() &&
                                   _interactionState.Pending == null &&
                                   !decisionExpired;

                uint? selectedTileId = beamSwapOpen
                    ? _selectedBeamHandTile
                    : (canInteract && !tileMarkOpen ? SelectedHandEntity() : null);

                state.ShowTenpai = LocalLiteRunContext.Enabled && humanControl && !view.Paused &&
                    !AnimationsSuspended && !_sessionViewDetachedForLifecycle && !tileMarkOpen && !beamSwapOpen &&
                    !(_sleeveBloomDialog != null && _sleeveBloomDialog.activeSelf) &&
                    !view.Board.SessionFinished && view.Board.Phase is not (PlayerGamePhase.RoundEnd or PlayerGamePhase.MatchEnd);
                state.Furiten = own.Furiten;
                if (state.ShowTenpai) state.OwnDiscardHistory.AddRange(own.DiscardHistory);

                bool IsTileEnabled(uint tileId)
                {
                    if (!canInteract) return false;
                    if (tileMarkOpen)
                    {
                        var mark = own.Cheat?.TileMark;
                        if (mark == null || mark.SelectableTileIds.Count == 0) return false;
                        for (int k = 0; k < mark.SelectableTileIds.Count; k++)
                        {
                            if (mark.SelectableTileIds[k] == tileId) return true;
                        }
                        return false;
                    }
                    if (beamSwapOpen)
                    {
                        var beam = own.Cheat?.BeamSwap;
                        return (!IsV3TableActive || own.LocalWallPositions != null) && beam != null && tileId != own.DrawnTileId && tileId != beam.DrawnTileId &&
                               beam.SelectableHandTileIds.Contains(tileId);
                    }
                    if (_riichiDeclarationMode)
                    {
                        return IsConfirmedRiichiCandidate(tileId);
                    }
                    return IsConfirmedDiscardCandidate(tileId);
                }

                bool IsTilePreselected(uint tileId) =>
                    tileMarkOpen && _tileMarkSelectedTiles.Contains(tileId);

                // Keep PlayerTableV3Mapper's area-aware HandMarked/DrawnMarked intact so NOT_VISIBLE
                // and non-OWN_HAND marks never light up on own hand; rebuild only if count mismatched.
                int viewerSeat = view.Identity.Seat;
                bool keepMapperMarks = state.HandMarked.Count == _displayedClosedTiles.Count;
                if (!keepMapperMarks)
                {
                    state.HandMarked.Clear();
                }

                state.HandDisabled.Clear();
                state.HandPreselected.Clear();
                for (int i = 0; i < _displayedClosedTiles.Count; i++)
                {
                    uint tileId = _displayedClosedTiles[i];
                    if (selectedTileId.HasValue && selectedTileId.Value == tileId)
                    {
                        state.Selected = i;
                    }
                    state.HandDisabled.Add(!IsTileEnabled(tileId));
                    if (!keepMapperMarks)
                    {
                        state.HandMarked.Add(own.Cheat != null && TileTextHelper.IsOwnHandMarked(own.Cheat.TileMark, tileId, viewerSeat));
                    }
                    state.HandPreselected.Add(IsTilePreselected(tileId));
                }

                if (own.DrawnTileId.HasValue)
                {
                    uint drawnId = own.DrawnTileId.Value;
                    if (selectedTileId.HasValue && selectedTileId.Value == drawnId)
                    {
                        state.Selected = _displayedClosedTiles.Count;
                    }
                    state.DrawnDisabled = !IsTileEnabled(drawnId);
                    if (!keepMapperMarks)
                    {
                        state.DrawnMarked = own.Cheat != null && TileTextHelper.IsOwnHandMarked(own.Cheat.TileMark, drawnId, viewerSeat);
                    }
                    state.DrawnPreselected = IsTilePreselected(drawnId);
                }
                else
                {
                    state.DrawnDisabled = false;
                    state.DrawnMarked = false;
                    state.DrawnPreselected = false;
                }
                state.TenpaiPreview = state.ShowTenpai && state.Selected >= 0 && selectedTileId.HasValue &&
                    IsTileEnabled(selectedTileId.Value);
            }

            _v3TableView.ApplyState(state);
            SyncDisplayedScoreBridge(view);
        }

        private void SyncDisplayedScoreBridge(PlayerTableViewState view)
        {
            if (_v3TableView != null && LocalLiteRunContext.Enabled && view.Identity.IsPrivateAuthorized &&
                view.Board.Phase is not (PlayerGamePhase.RoundEnd or PlayerGamePhase.MatchEnd) &&
                view.Board.Scores.Count == 4 && _navigation is ILocalLiteDisplayedScoreBridge scoreBridge)
            {
                var scores = new long[4];
                var present = new bool[4];
                foreach (var score in view.Board.Scores)
                {
                    if (score.Seat < 0 || score.Seat >= 4 || present[score.Seat]) return;
                    present[score.Seat] = true;
                    scores[score.Seat] = score.Score;
                }
                scoreBridge.CaptureDisplayedScores(view.Identity.SessionId, view.Identity.RoomId,
                    view.Identity.RoundId, view.Identity.ScopeId, view.Identity.Generation,
                    view.Identity.OwnerEpoch, view.Identity.BindingEpoch, view.Identity.ConnectionEpoch, scores,
                    _v3TableView.MotionMode == V3MotionMode.Normal);
            }
        }

        private void RenderOwnHand(PlayerTableViewState view)
        {
            bool hasPrivateHand = view.Identity.IsPrivateAuthorized && view.Own != null;

            if (IsV3TableActive)
            {
                HideLegacyOwnHand();
                if (!hasPrivateHand)
                {
                    ScrubPrivateDisplay();
                }
                else
                {
                    UpdateDisplayedClosedTiles(view);
                }
                SyncV3TableState(view);
                return;
            }

            if (_ownHandPanelRoot != null)
            {
                _ownHandPanelRoot.SetActive(hasPrivateHand);
            }

            if (!hasPrivateHand)
            {
                ScrubPrivateDisplay();
                return;
            }

            var own = view.Own!;
            UpdateDisplayedClosedTiles(view);
            var closed = _displayedClosedTiles;
            uint? selectedTileId = SelectedHandEntity();

            bool useV3HandCap = IsV3TableActive;
            ResolveOwnTileEdgeColors(out Color v3BackYellow, out Color v3FrontWhite);

            for (int i = 0; i < _handTileButtons.Length; i++)
            {
                var btn = _handTileButtons[i];
                var txt = i < _handTileTexts.Length ? _handTileTexts[i] : null;
                var badge = i < _handTileMarkBadges.Length ? _handTileMarkBadges[i] : null;

                if (i < closed.Count)
                {
                    uint tileId = closed[i];
                    if (btn != null) btn.gameObject.SetActive(true);
                    bool faceRendered = LocalLiteRunContext.Enabled && btn != null &&
                                        TileFaceSprites.Render(btn.transform, tileId,
                                            selectedTileId.HasValue && selectedTileId.Value == tileId,
                                            acceptsPointer: true,
                                            renderV3StandingCap: useV3HandCap,
                                            v3BackColor: v3BackYellow,
                                            v3FrontColor: v3FrontWhite);
                    if (txt != null)
                    {
                        bool isSelected = selectedTileId.HasValue && selectedTileId.Value == tileId;
                        string markStr = (own.Cheat != null && TileTextHelper.IsOwnHandMarked(own.Cheat.TileMark, tileId, view.Identity.Seat)) ? "★" : "";
                        txt.text = faceRendered ? string.Empty : $"{markStr}{TileTextHelper.FormatTile(tileId)}";
                        txt.color = isSelected ? Color.yellow : Color.white;
                    }
                    if (badge != null)
                    {
                        badge.SetActive(own.Cheat != null && TileTextHelper.IsOwnHandMarked(own.Cheat.TileMark, tileId, view.Identity.Seat));
                        if (badge.activeSelf) badge.transform.SetAsLastSibling();
                    }
                }
                else
                {
                    if (btn != null)
                    {
                        TileFaceSprites.Hide(btn.transform);
                        btn.gameObject.SetActive(false);
                    }
                    if (badge != null) badge.SetActive(false);
                    if (txt != null) txt.text = string.Empty;
                }
            }

            if (_drawnTileButton != null)
            {
                if (own.DrawnTileId.HasValue)
                {
                    _drawnTileButton.gameObject.SetActive(true);
                    uint tileId = own.DrawnTileId.Value;
                    bool isSelected = selectedTileId.HasValue && selectedTileId.Value == tileId;
                    bool isMarked = own.Cheat != null && TileTextHelper.IsOwnHandMarked(own.Cheat.TileMark, tileId, view.Identity.Seat);
                    bool faceRendered = LocalLiteRunContext.Enabled &&
                                        TileFaceSprites.Render(_drawnTileButton.transform, tileId, isSelected,
                                            acceptsPointer: true,
                                            renderV3StandingCap: useV3HandCap,
                                            v3BackColor: v3BackYellow,
                                            v3FrontColor: v3FrontWhite);
                    if (_drawnTileText != null)
                    {
                        string markStr = isMarked ? "★" : "";
                        _drawnTileText.text = faceRendered ? string.Empty : $"摸牌:{markStr}{TileTextHelper.FormatTile(tileId)}";
                        _drawnTileText.color = isSelected ? Color.yellow : Color.white;
                    }
                    if (_drawnTileMarkBadge != null)
                    {
                        _drawnTileMarkBadge.SetActive(isMarked);
                        if (isMarked) _drawnTileMarkBadge.transform.SetAsLastSibling();
                    }
                }
                else
                {
                    TileFaceSprites.Hide(_drawnTileButton.transform);
                    _drawnTileButton.gameObject.SetActive(false);
                    if (_drawnTileText != null) _drawnTileText.text = string.Empty;
                    if (_drawnTileMarkBadge != null) _drawnTileMarkBadge.SetActive(false);
                }
            }
        }

        /// <summary>
        /// The hand entity currently highlighted by the interaction state. A confirmed
        /// discard is stored as an Action selection (no BeamSwap HandTileId), so its first
        /// tile must be used; cheat dialogs keep using the explicit HandTileId selection.
        /// </summary>
        private uint? SelectedHandEntity()
        {
            TableSelection selection = _interactionState.Selection;
            if (selection.Kind == TableSelectionKind.Action &&
                selection.Action != null &&
                (selection.Action.Action == PlayerActionKind.DiscardTile ||
                 selection.Action.Action == PlayerActionKind.DeclareRiichi) &&
                selection.Action.TileIds.Count > 0)
            {
                return selection.Action.TileIds[0];
            }

            return selection.HandTileId;
        }

        private void RenderActionButtons(PlayerTableViewState view)
        {
            bool humanControl = view.Own?.Control != null && !view.Own.Control.ControlledByComputer;
            bool decisionExpired = IsCurrentDecisionExpired(view);
            bool hasDecision = view.Identity.IsPrivateAuthorized &&
                               view.Own?.Decision != null &&
                               humanControl &&
                               !HasPendingControl() &&
                               _interactionState.Pending == null &&
                               !decisionExpired &&
                               !view.Paused &&
                               !AnimationsSuspended &&
                               UiInputLifecycle.Instance.AcceptingInput;

            bool candidatePanelOpen = IsV3TableActive &&
                                      _candidateSelectionPanel != null &&
                                      _candidateSelectionPanel.activeSelf;

            if (!hasDecision || view.Own?.Decision == null)
            {
                _riichiDeclarationMode = false;
                if (_actionPanelRoot != null)
                {
                    _actionPanelRoot.SetActive(false);
                }
                SetButtonActive(_discardButton, false);
                SetButtonActive(_chiButton, false);
                SetButtonActive(_ponButton, false);
                SetButtonActive(_kanButton, false);
                SetButtonActive(_riichiButton, false);
                SetButtonActive(_tsumoButton, false);
                SetButtonActive(_ronButton, false);
                SetButtonActive(_passButton, false);
                SetButtonActive(_cancelSelectionButton, false);
                SetButtonActive(_specialActionButton, false);
                if (_candidateSelectionPanel != null && _candidateSelectionPanel.activeSelf)
                {
                    CloseCandidateSelectionPanel();
                }
                return;
            }

            if (IsV3TableActive && (_v3BeamActive || _v3TableView?.IsWallInteractive == true))
            {
                // Preserve valid _riichiDeclarationMode & hand selection while wall preview temporarily covers table actions.
                if (_actionPanelRoot != null)
                {
                    _actionPanelRoot.SetActive(false);
                }
                SetButtonActive(_discardButton, false);
                SetButtonActive(_chiButton, false);
                SetButtonActive(_ponButton, false);
                SetButtonActive(_kanButton, false);
                SetButtonActive(_riichiButton, false);
                SetButtonActive(_tsumoButton, false);
                SetButtonActive(_ronButton, false);
                SetButtonActive(_passButton, false);
                SetButtonActive(_cancelSelectionButton, false);
                SetButtonActive(_specialActionButton, false);
                if (_candidateSelectionPanel != null && _candidateSelectionPanel.activeSelf)
                {
                    CloseCandidateSelectionPanel();
                }
                return;
            }

            if (_actionPanelRoot != null)
            {
                bool hideRootForCandidates = candidatePanelOpen &&
                                             _candidateSelectionPanel != null &&
                                             !_candidateSelectionPanel.transform.IsChildOf(_actionPanelRoot.transform);
                _actionPanelRoot.SetActive(!hideRootForCandidates);
            }

            var decision = view.Own.Decision;
            bool canDiscard = false;
            bool canChi = false;
            bool canPon = false;
            bool canKan = false;
            bool canRiichi = false;
            bool canTsumo = false;
            bool canRon = false;
            bool canPass = false;
            bool canAbortiveDraw = false;
            bool canAgariYame = false;

            for (int i = 0; i < decision.Candidates.Count; i++)
            {
                switch (decision.Candidates[i].Action)
                {
                    case PlayerActionKind.DiscardTile: canDiscard = true; break;
                    case PlayerActionKind.DeclareChi: canChi = true; break;
                    case PlayerActionKind.DeclarePon: canPon = true; break;
                    case PlayerActionKind.DeclareKan: canKan = true; break;
                    case PlayerActionKind.DeclareRiichi: canRiichi = true; break;
                    case PlayerActionKind.DeclareTsumo: canTsumo = true; break;
                    case PlayerActionKind.DeclareRon: canRon = true; break;
                    case PlayerActionKind.Pass: canPass = true; break;
                    case PlayerActionKind.DeclareAbortiveDraw: canAbortiveDraw = true; break;
                    case PlayerActionKind.DeclareAgariYame: canAgariYame = true; break;
                }
            }

            if (_riichiDeclarationMode && (!canRiichi || !IsV3TableActive))
            {
                _riichiDeclarationMode = false;
            }

            // A confirmed discard or riichi selection is an Action-kind selection;
            // it deliberately carries no BeamSwap HandTileId.
            var selectedAction = _interactionState.Selection.Kind == TableSelectionKind.Action
                ? _interactionState.Selection.Action
                : null;
            bool discardSelected = selectedAction != null && selectedAction.Action == PlayerActionKind.DiscardTile;
            bool riichiSelected = selectedAction != null &&
                                  selectedAction.Action == PlayerActionKind.DeclareRiichi &&
                                  selectedAction.TileIds.Count > 0;
            bool canDraw = FindDrawOption(view) != null;

            if (IsV3TableActive && _riichiDeclarationMode)
            {
                SetButtonActive(_discardButton, riichiSelected);
                SetActionLabel(_discardButton, "确认立直");
                SetButtonActive(_chiButton, false);
                SetButtonActive(_ponButton, false);
                SetButtonActive(_kanButton, false);
                SetButtonActive(_riichiButton, true);
                SetActionLabel(_riichiButton, "取消立直");
                SetButtonActive(_tsumoButton, false);
                SetButtonActive(_ronButton, false);
                SetButtonActive(_passButton, false);
                SetButtonActive(_cancelSelectionButton, true);
                SetActionLabel(_cancelSelectionButton, "取消选择");
                SetButtonActive(_specialActionButton, false);
            }
            else
            {
                // Local play commits an ordinary discard only from the second click
                // on the same confirmed physical tile. Fixture draw confirmation still
                // uses this button when the host explicitly offers DrawTile.
                SetButtonActive(_discardButton,
                    canDraw || (!LocalLiteRunContext.Enabled && canDiscard && discardSelected));
                if (LocalLiteRunContext.Enabled || IsV3TableActive)
                    SetActionLabel(_discardButton, canDraw ? "摸牌" : "出牌");
                SetButtonActive(_chiButton, canChi);
                SetButtonActive(_ponButton, canPon);
                SetButtonActive(_kanButton, canKan);
                SetButtonActive(_riichiButton, canRiichi);
                if (IsV3TableActive)
                    SetActionLabel(_riichiButton, "立直");
                SetButtonActive(_tsumoButton, canTsumo);
                SetButtonActive(_ronButton, canRon);
                SetButtonActive(_passButton, canPass);
                if (IsV3TableActive)
                    SetActionLabel(_passButton, "过");
                SetButtonActive(_cancelSelectionButton, _interactionState.Selection.HasSelection);
                if (IsV3TableActive)
                    SetActionLabel(_cancelSelectionButton, "取消选择");

                bool canSpecial = IsV3TableActive && (canAbortiveDraw || canAgariYame);
                if (canSpecial)
                {
                    EnsureSpecialActionButton();
                    SetButtonActive(_specialActionButton, _specialActionButton != null);
                    SetActionLabel(_specialActionButton, canAgariYame ? "和了终局" : "流局申请");
                }
                else
                {
                    SetButtonActive(_specialActionButton, false);
                }
            }

            if (candidatePanelOpen)
            {
                SetButtonActive(_discardButton, false);
                SetButtonActive(_chiButton, false);
                SetButtonActive(_ponButton, false);
                SetButtonActive(_kanButton, false);
                SetButtonActive(_riichiButton, false);
                SetButtonActive(_tsumoButton, false);
                SetButtonActive(_ronButton, false);
                SetButtonActive(_passButton, false);
                SetButtonActive(_cancelSelectionButton, false);
                SetButtonActive(_specialActionButton, false);
            }

            if (IsV3TableActive)
            {
                ReflowV3ActionButtons();
                ApplyV3ActionButtonStyles();
            }
        }

        private void EnsureSpecialActionButton()
        {
            if (_specialActionButton != null || _actionPanelRoot == null) return;
            Button? template = _passButton != null ? _passButton : _tsumoButton;
            if (template == null) return;
            _specialActionButton = Instantiate(template, _actionPanelRoot.transform);
            _specialActionButton.name = "SpecialActionButton";
            _specialActionButton.onClick.RemoveAllListeners();
            _specialActionButton.onClick.AddListener(OnSpecialActionButtonClicked);
            if (_v3OriginalGeometryCaptured)
            {
                CaptureRect(_specialActionButton.GetComponent<RectTransform>(), out Vector2 pos, out Vector2 size);
                _origActionButtonRects.Add((_specialActionButton, pos, size));
                Image? img = _specialActionButton.GetComponent<Image>();
                _origActionButtonColors.Add((_specialActionButton, img != null ? img.color : Color.white));
            }
        }

        private readonly List<Button> _shownCommands = new List<Button>(10);
        private void ReflowV3ActionButtons()
        {
            if (!_v3OriginalGeometryCaptured) return;
            _shownCommands.Clear();
            foreach (var item in _origActionButtonRects)
                if (item.Btn != null && item.Btn.gameObject.activeSelf) _shownCommands.Add(item.Btn);
            LayoutCommands(_shownCommands);
        }

        private bool IsMeldCommand(Button button)
            => button == _chiButton || button == _ponButton || button == _kanButton;

        private void LayoutCommands(List<Button> buttons)
        {
            // The action panel is centred at (640,512) on the 1280x720 canvas.
            // Only the available melds contribute to the width of the left group.
            int count = 0, index = 0, other = 0;
            foreach (var button in buttons)
                if (IsMeldCommand(button)) count++;
            foreach (var button in buttons)
            {
                float x, y = -58f, width, height = 48f;
                if (IsMeldCommand(button))
                {
                    x = -382f + (index++ - (count - 1) * .5f) * 72f;
                    width = 66f;
                }
                else if (button == _riichiButton) { x = -230f; width = _riichiDeclarationMode ? 92f : 80f; }
                else if (button == _passButton) { x = 320f; width = 64f; }
                else
                {
                    // Leave the pass target fixed between the other right-side actions.
                    x = other % 2 == 0 ? 220f : 420f;
                    y += (other++ / 2) * 48f;
                    width = 94f;
                    height = 42f;
                }
                SetRect((RectTransform)button.transform, new Vector2(x, y), new Vector2(width, height));
            }
        }

        private void ApplyV3ActionButtonStyles()
        {
            foreach (Button button in _shownCommands)
            {
                var kind = button == _chiButton ? PlateKind.Chi :
                    button == _ponButton ? PlateKind.Pon :
                    button == _kanButton ? PlateKind.Kan :
                    button == _passButton ? PlateKind.Pass :
                    button == _riichiButton ? (_riichiDeclarationMode ? PlateKind.Amber : PlateKind.Riichi) :
                    button == _cancelSelectionButton ? PlateKind.Quiet :
                    button == _specialActionButton ? PlateKind.Blue :
                    button == _ronButton ? PlateKind.Ron :
                    button == _tsumoButton ? PlateKind.Tsumo : PlateKind.Jade;
                V3CommandPlate.Style(button, kind, 18);
            }
        }

        private Color _oldCheatBackground, _oldPointsColor;
        private bool _dockVisible;
        private void ConfigureSkillDock(bool show)
        {
            if (_cheatPanelRoot == null || _cheatPointsText == null) return;
            var panel = (RectTransform)_cheatPanelRoot.transform;
            var background = panel.GetComponent<Image>();
            if (!show)
            {
                if (!_dockVisible) return;
                _dockVisible = false;
                if (background != null) background.color = _oldCheatBackground;
                _cheatPointsText.color = _oldPointsColor;
                panel.Find("V3CommandPlate")?.gameObject.SetActive(false);
                V3CommandPlate.Restore(_tileMarkButton);
                V3CommandPlate.Restore(_sleeveBloomButton);
                V3CommandPlate.Restore(_beamSwapButton);
                return;
            }
            if (!_dockVisible)
            {
                if (background != null) { _oldCheatBackground = background.color; background.color = Color.clear; }
                _oldPointsColor = _cheatPointsText.color;
                _dockVisible = true;
            }
            // Aligned with the hand, just beyond the right edge of a full draw.
            SetRect(panel, new Vector2(526f, -300f), new Vector2(202f, 104f));
            var counter = V3CommandPlate.Mount(panel, PlateKind.Caption).rectTransform;
            counter.anchorMin = counter.anchorMax = new Vector2(.5f,.5f);
            SetRect(counter, new Vector2(0f, 40f), new Vector2(202f, 24f));
            SetRect(_cheatPointsText.rectTransform, new Vector2(0f, 40f), new Vector2(196f, 23f));
            _cheatPointsText.color = new Color32(255,218,146,255);
            SetRect(_tileMarkButton?.transform as RectTransform, new Vector2(-68f, -14f), new Vector2(64f, 76f));
            SetRect(_sleeveBloomButton?.transform as RectTransform, new Vector2(0f, -14f), new Vector2(64f, 76f));
            SetRect(_beamSwapButton?.transform as RectTransform, new Vector2(68f, -14f), new Vector2(64f, 76f));
        }

        private static void StyleSkill(Button? button, PlateKind kind, string title, string status, bool armed = false)
        {
            if (button == null) return;
            V3CommandPlate.Style(button, kind, 13f, armed);
            SetActionLabel(button, $"{title}\n{status}");
        }

        private static void SetV3ButtonVisual(Button? button, Color fillColor)
        {
            if (button == null) return;
            Image? img = button.GetComponent<Image>();
            if (img != null)
            {
                img.color = fillColor;
            }
            var label = button.GetComponentInChildren<TMP_Text>(true);
            if (label != null)
            {
                label.color = Color.white;
            }
        }

        private static void SetV3ActionButtonTypography(Button? button)
        {
            if (button == null) return;
            var label = button.GetComponentInChildren<TMP_Text>(true);
            if (label == null) return;
            label.enableAutoSizing = true;
            label.fontSizeMin = 9.5f;
            label.fontSizeMax = 14.5f;
            label.overflowMode = TextOverflowModes.Truncate;
        }

        private bool HasPendingControl()
        {
            TablePendingIntent? pending = _interactionState.Pending;
            return pending != null &&
                   (pending.Intent.Kind == CommandKind.ClaimControl ||
                    pending.Intent.Kind == CommandKind.ReleaseControl);
        }

        private void RenderCheats(PlayerTableViewState view)
        {
            if (LocalLiteRunContext.Enabled)
            {
                RenderLocalCheats(view);
                return;
            }

            bool canCheat = view.Identity.IsPrivateAuthorized &&
                            view.Own?.Cheat != null &&
                            view.Own.Control != null &&
                            !view.Own.Control.ControlledByComputer &&
                            !HasPendingControl();

            if (_cheatPanelRoot != null)
            {
                _cheatPanelRoot.SetActive(canCheat);
            }

            if (!canCheat || view.Own?.Cheat == null)
            {
                if (_cheatPointsText != null) _cheatPointsText.text = string.Empty;
                SetButtonActive(_tileMarkButton, false);
                SetButtonActive(_sleeveBloomButton, false);
                SetButtonActive(_beamSwapButton, false);
                SetButtonActive(_preparationButton, false);
                CloseAllCheatDialogs();
                return;
            }

            var cheat = view.Own.Cheat;
            if (_cheatPointsText != null)
            {
                _cheatPointsText.text = $"出千点数: {cheat.CheatPoints}";
            }

            bool hasDecision = view.Own.Decision != null;
            var sleeveState = cheat.ImmediateSleeveBloom ?? cheat.OffTurnSleeveBloom;
            SetButtonActive(_tileMarkButton, cheat.TileMark != null && hasDecision);
            SetButtonActive(_sleeveBloomButton, sleeveState != null || hasDecision || !string.IsNullOrEmpty(cheat.WindowId));
            SetButtonActive(_beamSwapButton, cheat.BeamSwap != null || hasDecision);
            SetButtonActive(_preparationButton, cheat.Preparation != null);

            UpdateSleeveBloomDialog(sleeveState);
            UpdateBeamSwapDialog(cheat.BeamSwap);
            UpdatePreparationDialog(cheat.Preparation);
        }

        private void RenderLocalCheats(PlayerTableViewState view)
        {
            var own = view.Own;
            var cheat = own?.Cheat;
            bool visible = view.Identity.IsPrivateAuthorized && cheat != null &&
                           view.Board.Phase != PlayerGamePhase.RoundEnd && view.Board.Phase != PlayerGamePhase.MatchEnd;
            bool human = visible && own?.Control?.ControlledByComputer == false && !HasPendingControl();
            bool ownTurn = view.Board.CurrentSeat == view.Identity.Seat;
            var sleeve = human ? cheat?.ImmediateSleeveBloom ?? cheat?.OffTurnSleeveBloom : null;
            var beam = human ? cheat?.BeamSwap : null;
            bool runtimeArming = cheat?.LifecycleMode == PlayerCheatLifecycleMode.RuntimeArming;
            if (runtimeArming || !human || (ownTurn && own?.DrawnTileId.HasValue == true)) _sleeveBeforeDraw = false;
            if (_cheatPanelRoot != null) _cheatPanelRoot.SetActive(visible);
            if (_cheatPointsText != null)
            {
                if (!visible || cheat == null)
                {
                    _cheatPointsText.text = string.Empty;
                }
                else if (IsV3TableActive)
                {
                    _cheatPointsText.text = FormatV3CheatSummary(cheat, sleeve);
                }
                else
                {
                    _cheatPointsText.text = $"出千点数: {cheat.CheatPoints}";
                }
            }

            if (visible && cheat != null && !string.IsNullOrEmpty(cheat.CheatSkipReason))
            {
                if (!string.Equals(_lastDisplayedSkipReason, cheat.CheatSkipReason, StringComparison.Ordinal))
                {
                    _lastDisplayedSkipReason = cheat.CheatSkipReason;
                    UpdateStatusText(FormatSkipReason(cheat.CheatSkipReason));
                }
            }
            else if (cheat != null && string.IsNullOrEmpty(cheat.CheatSkipReason))
            {
                _lastDisplayedSkipReason = null;
            }

            bool hasDecision = human && own?.Decision != null &&
                !own.Decision.Countdown.IsExpired(_clientClock.MonotonicMilliseconds);
            bool canStart = hasDecision && sleeve == null && beam == null;
            bool riichi = view.Seat(view.Identity.Seat)?.Riichi == true;
            bool canMark = canStart && ownTurn && !riichi &&
                cheat is { CheatPoints: >= 10, TileMark: { } mark } &&
                CountActiveMarkedTiles(mark) + mark.RequiredTiles <= 12 && mark.SelectableTileIds.Count >= mark.RequiredTiles &&
                (view.Board.Phase == PlayerGamePhase.CheatWindow || view.Board.Phase == PlayerGamePhase.Discard);

            SetLocalCheatButton(_tileMarkButton, visible, canMark, "落汗");

            if (runtimeArming && cheat != null)
            {
                bool offerActive = sleeve != null || beam != null;
                bool canArmOrSwitch = human && !offerActive && cheat.CheatPoints >= 10;
                bool canDisarm = human && !offerActive;
                PlayerArmedDrawCheatKind armed = cheat.ArmedCheatKind;

                bool sleeveAvailable = sleeve != null ||
                    (armed == PlayerArmedDrawCheatKind.SleeveBloom ? canDisarm : canArmOrSwitch);
                string sleeveLabel = sleeve != null
                    ? "选择袖牌"
                    : cheat.SleeveBloomReservation != null ? "袖里已预留"
                    : armed == PlayerArmedDrawCheatKind.SleeveBloom
                        ? "已开启袖里藏花(点击取消)"
                        : armed == PlayerArmedDrawCheatKind.BeamSwap
                            ? "切换袖里藏花"
                            : "开启袖里藏花";
                SetLocalCheatButton(_sleeveBloomButton, visible, sleeveAvailable, sleeveLabel);

                bool beamAvailable = beam != null ||
                    (!riichi && (armed == PlayerArmedDrawCheatKind.BeamSwap ? canDisarm : canArmOrSwitch));
                string beamLabel = beam != null
                    ? "选择替换牌"
                    : riichi
                        ? "移花接木(立直禁用)"
                        : armed == PlayerArmedDrawCheatKind.BeamSwap
                            ? "已开启移花接木(点击取消)"
                            : armed == PlayerArmedDrawCheatKind.SleeveBloom
                                ? "切换移花接木"
                                : "开启移花接木";
                SetLocalCheatButton(_beamSwapButton, visible, beamAvailable, beamLabel);

                if (beam != null && !string.Equals(_currentBeamOfferId, beam.OfferId, StringComparison.Ordinal))
                {
                    _currentBeamOfferId = beam.OfferId;
                    _selectedBeamHandTile = null;
                    _selectedBeamCandidate = null;
                    if (!IsV3TableActive && _beamSwapDialog != null) _beamSwapDialog.SetActive(true);
                }
                if (IsV3TableActive && beam != null && CanUseV3Beam(view) &&
                    !string.Equals(_v3OpenedBeamOfferId, beam.OfferId, StringComparison.Ordinal))
                {
                    _currentBeamOfferId = beam.OfferId;
                    _v3BeamActive = true;
                    _v3BeamBindingKey = BeamSwapPresentationPolicy.BindingKey(view);
                    _selectedBeamHandTile = null;
                    _selectedBeamCandidate = null;
                    if (_beamSwapDialog != null) _beamSwapDialog.SetActive(false);
                    SyncV3TableState(view);
                    bool positioned = _v3TableView?.OpenWallAt(beam.Candidates.Count > 0 ? (int)beam.Candidates[0].SlotKind : 0,
                        beam.Candidates.Count > 0 ? (int)beam.Candidates[0].SlotIndex : 0) == true;
                    if (positioned) _v3OpenedBeamOfferId = beam.OfferId;
                }
            }
            else
            {
                // A draw clears LastDiscard. The rivers and melds still distinguish a normal
                // or replacement draw from the dealer's extra tile after the initial deal.
                bool canUseDrawTrick = canStart && ownTurn && own?.DrawnTileId.HasValue == true &&
                    view.Board.Phase == PlayerGamePhase.CheatWindow &&
                    HasDiscardOrMeld(view);
                bool canStartSleeve = human && sleeve == null && beam == null &&
                    cheat is { CheatPoints: >= 10, SleeveBloomReservation: null };
                bool canPreselect = canStartSleeve && CanPreselectSleeve(view) && !HasOffTurnSleeveDecision(view);
                bool canActivateSleeve = canStartSleeve && (canUseDrawTrick || hasDecision && HasOffTurnSleeveDecision(view));
                bool canActivateBeam = canUseDrawTrick && !riichi && cheat?.CheatPoints >= 10;

                SetLocalCheatButton(_sleeveBloomButton, visible, sleeve != null || canPreselect || canActivateSleeve,
                    sleeve != null ? "选择袖牌" : cheat?.SleeveBloomReservation != null ? "袖里已预留" : _sleeveBeforeDraw ? "取消袖里藏花" : canPreselect ? "待开袖里藏花" : "袖里藏花");
                SetLocalCheatButton(_beamSwapButton, visible, beam != null || canActivateBeam,
                    beam != null ? "选择替换牌" : "移花接木");
            }

            if (IsV3TableActive && visible && cheat != null)
            {
                bool full = cheat.TileMark != null && CountActiveMarkedTiles(cheat.TileMark) + MarkSize > 12;
                bool bloomArmed = cheat.ArmedCheatKind == PlayerArmedDrawCheatKind.SleeveBloom || _sleeveBeforeDraw;
                bool swapArmed = cheat.ArmedCheatKind == PlayerArmedDrawCheatKind.BeamSwap;
                string fee = cheat.CheatPoints >= 10 ? "10 点" : "点数不足";
                string markHint = riichi ? "立直禁用" : full ? "已满" : canMark ? "10 点" :
                    !ownTurn ? "等待回合" : fee;
                string bloomHint = sleeve != null ? "选择袖牌" : cheat.SleeveBloomReservation != null ? "已预留" :
                    bloomArmed ? "点击取消" : swapArmed ? "切换 10 点" : fee;
                string swapHint = beam != null ? "选择换牌" : riichi ? "立直禁用" :
                    swapArmed ? "点击取消" : bloomArmed ? "切换 10 点" : fee;
                StyleSkill(_tileMarkButton, PlateKind.Mark, "落汗", markHint);
                StyleSkill(_sleeveBloomButton, PlateKind.Bloom, "袖里藏花", bloomHint, bloomArmed || sleeve != null);
                StyleSkill(_beamSwapButton, PlateKind.Swap, "移花接木", swapHint, swapArmed || beam != null);
            }
            SetButtonActive(_preparationButton, false);
            if (!canMark && _tileMarkDialog?.activeSelf == true) CloseTileMarkDialog();
            if (sleeve != null && _sleeveBloomDialog != null)
            {
                _currentSleeveOfferId = sleeve.OfferId;
                _sleeveBloomDialog.SetActive(true);
            }
            UpdateSleeveBloomDialog(sleeve);
            UpdateBeamSwapDialog(beam);
        }

        private void SetLocalCheatButton(Button? button, bool visible, bool available, string label)
        {
            if (button == null) return;
            button.gameObject.SetActive(visible);
            button.interactable = visible && available;
            if (!IsV3TableActive) SetActionLabel(button, label);
        }

        private static bool HasDiscardOrMeld(PlayerTableViewState view)
        {
            foreach (PlayerSeatState seat in view.Seats)
            {
                if (seat.Discards.Count > 0 || seat.Melds.Count > 0) return true;
            }
            return false;
        }

        private static bool HasOffTurnSleeveDecision(PlayerTableViewState view) =>
            view.Board.CurrentSeat != view.Identity.Seat && view.Own?.Decision != null &&
            !string.IsNullOrEmpty(view.Own.Cheat?.WindowId);

        private static PlayerLegalActionState? FindDrawOption(PlayerTableViewState view)
        {
            if (!LocalLiteRunContext.Enabled || view.Board.CurrentSeat != view.Identity.Seat ||
                (view.Board.Phase != PlayerGamePhase.Draw && view.Board.Phase != PlayerGamePhase.KanDraw) ||
                view.Own?.Decision == null)
                return null;

            foreach (PlayerLegalActionState choice in view.Own.Decision.Candidates)
                if (choice.Action == PlayerActionKind.DrawTile) return choice;
            return null;
        }

        private static bool CanPreselectSleeve(PlayerTableViewState view) =>
            view.Own?.Cheat != null &&
            (FindDrawOption(view) != null ||
             (view.Seat(view.Identity.Seat)?.Riichi == true &&
              view.Board.CurrentSeat != view.Identity.Seat &&
              (view.Board.Phase == PlayerGamePhase.CheatWindow || view.Board.Phase == PlayerGamePhase.Discard ||
               view.Board.Phase == PlayerGamePhase.ResponseWindow)));

        private static void SetActionLabel(Button? button, string value)
        {
            TMP_Text? label = button != null ? button.GetComponentInChildren<TMP_Text>(true) : null;
            if (label != null && label.text != value) label.text = value;
        }

        private void RenderSettlementNavigation(PlayerTableViewState view)
        {
            bool isRoundEnd = view.Board.Phase == PlayerGamePhase.RoundEnd;
            bool isMatchFinished = view.Board.Phase == PlayerGamePhase.MatchEnd;

            if (_nextRoundButton != null)
            {
            _nextRoundButton.gameObject.SetActive(!LocalLiteRunContext.Enabled && isRoundEnd && !isMatchFinished);
            }

            if (_viewSettlementButton != null)
            {
                _viewSettlementButton.gameObject.SetActive(isRoundEnd || isMatchFinished);
            }
        }

        /// <summary>
        /// Renders the owner-seat control panel strictly from the confirmed
        /// snapshot. Absent authority, a non-ready binding, a spectator role, or
        /// an unresolved request all fail closed (visible but disabled, with a
        /// reason); no button ever claims success before a confirmed state.
        /// </summary>
        private void RenderControl(PlayerTableViewState view)
        {
            if (_claimControlButton == null && _releaseControlButton == null && _controlStatusText == null)
            {
                return;
            }

            bool authorizedPlayer = view.Identity.Role == PlayerTableRole.Player &&
                                    view.Identity.IsPrivateAuthorized &&
                                    view.Own != null;
            if (!authorizedPlayer)
            {
                SetControlButtons(visible: false, claimInteractable: false, releaseInteractable: false);
                SetControlStatus(view.Identity.Role == PlayerTableRole.Spectator ? "观战模式：仅可查看" : string.Empty);
                return;
            }

            PlayerControlState? control = view.Own!.Control;
            if (control == null)
            {
                SetControlButtons(visible: true, claimInteractable: false, releaseInteractable: false);
                SetControlStatus("控制状态不可用：等待权威牌桌数据");
                return;
            }

            TablePendingIntent? pending = _interactionState.Pending;
            bool controlPending = pending != null &&
                                  (pending.Intent.Kind == CommandKind.ClaimControl ||
                                   pending.Intent.Kind == CommandKind.ReleaseControl);
            if (controlPending)
            {
                SetControlButtons(visible: true, claimInteractable: false, releaseInteractable: false);
                bool unknown = pending!.LastOutcome == TablePendingOutcome.Unknown ||
                               pending.NeedsReconciliation;
                SetControlStatus(unknown
                    ? "控制权变更结果未知，等待对账…"
                    : "控制权变更确认中…");
                return;
            }

            if (view.ConnectionState != TableConnectionState.Ready)
            {
                SetControlButtons(visible: true, claimInteractable: false, releaseInteractable: false);
                SetControlStatus("连接恢复中，暂不可变更控制权");
                return;
            }

            if (view.Paused || AnimationsSuspended || UiInputLifecycle.Instance.IsPaused || view.Board.SessionFinished)
            {
                SetControlButtons(visible: true, claimInteractable: false, releaseInteractable: false);
                SetControlStatus(view.Board.SessionFinished ? "牌局已结束" : "牌桌已暂停");
                return;
            }

            bool canSubmit = view.CanSubmit;
            bool automated = control.ControlledByComputer;
            SetControlButtons(
                visible: true,
                claimInteractable: canSubmit && automated,
                releaseInteractable: canSubmit && !automated);
            SetControlStatus(automated ? "当前控制：电脑托管" : "当前控制：本人");
        }

        private void SetControlButtons(bool visible, bool claimInteractable, bool releaseInteractable)
        {
            if (_claimControlButton != null)
            {
                _claimControlButton.gameObject.SetActive(visible);
                _claimControlButton.interactable = visible && claimInteractable;
            }

            if (_releaseControlButton != null)
            {
                _releaseControlButton.gameObject.SetActive(visible);
                _releaseControlButton.interactable = visible && releaseInteractable;
            }
        }

        private void SetControlStatus(string message)
        {
            if (_controlStatusText != null)
            {
                _controlStatusText.text = message ?? string.Empty;
            }
        }

        private void SetButtonActive(Button? button, bool active)
        {
            if (button != null)
            {
                bool wasActive = button.gameObject.activeSelf;
                bool responseButton = button == _chiButton || button == _ponButton || button == _kanButton ||
                    button == _ronButton || button == _passButton;
                if (!active && wasActive && responseButton && _responseFadeAllowed && IsV3TableActive &&
                    !AnimationsSuspended && (_responseWasWindow || _latestView?.Board.Phase == PlayerGamePhase.ResponseWindow) &&
                    _v3TableView?.MotionMode != V3MotionMode.Off)
                {
                    GameObject ghost = Instantiate(button.gameObject, button.transform.parent, false);
                    ghost.name = button.gameObject.name + "FadeOut";
                    CanvasGroup ghostGroup = ghost.GetComponent<CanvasGroup>();
                    if (ghostGroup == null) ghostGroup = ghost.AddComponent<CanvasGroup>();
                    ghostGroup.alpha = 1f; ghostGroup.interactable = false; ghostGroup.blocksRaycasts = false;
                    foreach (Graphic graphic in ghost.GetComponentsInChildren<Graphic>(true)) graphic.raycastTarget = false;
                    _responseFadeGhosts.Add((ghost, Time.unscaledTime));
                }
                button.gameObject.SetActive(active);
                button.interactable = active;
                if (!active)
                {
                    _responseFadeStarts.Remove(button);
                    CanvasGroup? oldGroup = button.GetComponent<CanvasGroup>();
                    if (oldGroup != null) oldGroup.alpha = 1f;
                }
                else if (!wasActive && responseButton && _responseFadeAllowed && IsV3TableActive && !AnimationsSuspended &&
                    _latestView?.Board.Phase == PlayerGamePhase.ResponseWindow && _v3TableView?.MotionMode != V3MotionMode.Off)
                {
                    CanvasGroup group = button.GetComponent<CanvasGroup>();
                    if (group == null) group = button.gameObject.AddComponent<CanvasGroup>();
                    group.alpha = 0f;
                    group.interactable = true;
                    group.blocksRaycasts = true;
                    _responseFadeStarts[button] = Time.unscaledTime;
                }
            }
        }

        private void UpdateResponseFades()
        {
            for (int i = _responseFadeGhosts.Count - 1; i >= 0; i--)
            {
                var item = _responseFadeGhosts[i];
                if (item.Ghost == null) { _responseFadeGhosts.RemoveAt(i); continue; }
                float progress = (Time.unscaledTime - item.Started) / .09f;
                if (progress >= 1f || !IsV3TableActive || AnimationsSuspended || _v3TableView?.MotionMode == V3MotionMode.Off)
                { Destroy(item.Ghost); _responseFadeGhosts.RemoveAt(i); continue; }
                CanvasGroup group = item.Ghost.GetComponent<CanvasGroup>();
                if (group != null) group.alpha = 1f - Mathf.Clamp01(progress);
            }
            if (_responseFadeStarts.Count == 0) return;
            _responseFadeFinished.Clear();
            foreach (var item in _responseFadeStarts)
            {
                Button button = item.Key;
                if (button == null || !button.gameObject.activeSelf) { _responseFadeFinished.Add(button); continue; }
                CanvasGroup group = button.GetComponent<CanvasGroup>();
                if (group == null) { _responseFadeFinished.Add(button); continue; }
                group.alpha = !IsV3TableActive || AnimationsSuspended || _v3TableView?.MotionMode == V3MotionMode.Off
                    ? 1f : Mathf.Clamp01((Time.unscaledTime - item.Value) / .09f);
                if (group.alpha >= 1f) _responseFadeFinished.Add(button);
            }
            foreach (Button button in _responseFadeFinished) _responseFadeStarts.Remove(button);
        }

        private void ClearResponseFades()
        {
            foreach (var item in _responseFadeStarts)
                if (item.Key != null && item.Key.TryGetComponent(out CanvasGroup group)) group.alpha = 1f;
            _responseFadeStarts.Clear();
            foreach (var item in _responseFadeGhosts) if (item.Ghost != null) Destroy(item.Ghost);
            _responseFadeGhosts.Clear();
        }

        private bool ConsumeInputLifecycle(GameObject? target)
        {
            if (UiInputLifecycle.Instance.IsPaused)
            {
                return false;
            }
            if (target != null && !UiInputLifecycle.Instance.ConsumeClickOrSubmit(target))
            {
                return false;
            }
            return true;
        }

        private void WireButtons()
        {
            if (_backButton != null)
                _backButton.onClick.AddListener(OnBackButtonClicked);

            if (_viewSettlementButton != null)
                _viewSettlementButton.onClick.AddListener(OnViewSettlementClicked);

            if (_nextRoundButton != null)
                _nextRoundButton.onClick.AddListener(OnNextRoundClicked);

            for (int i = 0; i < _handTileButtons.Length; i++)
            {
                int index = i;
                if (_handTileButtons[i] != null)
                    _handTileButtons[i].onClick.AddListener(() => OnHandTileClicked(index));
            }

            if (_drawnTileButton != null)
                _drawnTileButton.onClick.AddListener(OnDrawnTileClicked);

            if (_discardButton != null)
                _discardButton.onClick.AddListener(OnDiscardButtonClicked);

            if (_chiButton != null)
                _chiButton.onClick.AddListener(() => OnActionButtonClicked(PlayerActionKind.DeclareChi));

            if (_ponButton != null)
                _ponButton.onClick.AddListener(() => OnActionButtonClicked(PlayerActionKind.DeclarePon));

            if (_kanButton != null)
                _kanButton.onClick.AddListener(() => OnActionButtonClicked(PlayerActionKind.DeclareKan));

            if (_riichiButton != null)
                _riichiButton.onClick.AddListener(() => OnActionButtonClicked(PlayerActionKind.DeclareRiichi));

            if (_tsumoButton != null)
                _tsumoButton.onClick.AddListener(() => OnActionButtonClicked(PlayerActionKind.DeclareTsumo));

            if (_ronButton != null)
                _ronButton.onClick.AddListener(() => OnActionButtonClicked(PlayerActionKind.DeclareRon));

            if (_passButton != null)
                _passButton.onClick.AddListener(() => OnActionButtonClicked(PlayerActionKind.Pass));

            if (_cancelSelectionButton != null)
                _cancelSelectionButton.onClick.AddListener(OnCancelSelectionClicked);

            // Candidate sub-panel
            for (int i = 0; i < _candidateOptionButtons.Length; i++)
            {
                int optIdx = i;
                if (_candidateOptionButtons[i] != null)
                    _candidateOptionButtons[i].onClick.AddListener(() => OnCandidateOptionClicked(optIdx));
            }
            if (_cancelCandidateOptionButton != null)
                _cancelCandidateOptionButton.onClick.AddListener(OnCancelCandidateOptionClicked);

            // Cheats
            if (_tileMarkButton != null)
                _tileMarkButton.onClick.AddListener(OpenTileMarkDialog);

            if (_sleeveBloomButton != null)
                _sleeveBloomButton.onClick.AddListener(OpenSleeveBloomDialog);

            if (_beamSwapButton != null)
                _beamSwapButton.onClick.AddListener(OpenBeamSwapDialog);

            if (_preparationButton != null)
                _preparationButton.onClick.AddListener(OpenPreparationDialog);

            // Sub-dialog confirmation buttons
            if (_confirmTileMarkButton != null)
                _confirmTileMarkButton.onClick.AddListener(OnConfirmTileMarkClicked);

            if (_cancelTileMarkButton != null)
                _cancelTileMarkButton.onClick.AddListener(CloseTileMarkDialog);

            if (_sleeveStoreButton != null)
                _sleeveStoreButton.onClick.AddListener(() => OnSleeveChoiceClicked(SleeveBloomChoice.First));

            if (_sleeveSwapButton != null)
                _sleeveSwapButton.onClick.AddListener(() => OnSleeveChoiceClicked(SleeveBloomChoice.Second));

            if (_sleevePassButton != null)
                _sleevePassButton.onClick.AddListener(OnSleeveKeepOriginalClicked);

            if (_cancelSleeveButton != null)
                _cancelSleeveButton.onClick.AddListener(CloseSleeveBloomDialog);

            EnsureSleeveThirdButton();

            for (int b = 0; b < _beamSlotButtons.Length; b++)
            {
                int slotIndex = b;
                if (_beamSlotButtons[b] != null)
                    _beamSlotButtons[b].onClick.AddListener(() => OnBeamSlotClicked(slotIndex));
            }

            if (_confirmBeamSwapButton != null)
                _confirmBeamSwapButton.onClick.AddListener(OnConfirmBeamSwapClicked);

            if (_keepBeamOriginalButton != null)
                _keepBeamOriginalButton.onClick.AddListener(OnKeepBeamOriginalClicked);

            if (_cancelBeamButton != null)
                _cancelBeamButton.onClick.AddListener(CloseBeamSwapDialog);

            if (_seeThroughButton != null)
                _seeThroughButton.onClick.AddListener(OnToggleSeeThroughClicked);

            if (_confirmPreparationButton != null)
                _confirmPreparationButton.onClick.AddListener(OnConfirmPreparationClicked);

            if (_cancelPreparationButton != null)
                _cancelPreparationButton.onClick.AddListener(ClosePreparationDialog);
        }

        private void EnsureHandSortButton()
        {
            if (!(LocalLiteRunContext.Enabled || _localLitePresentationRequested) ||
                _handSortButton != null || _cancelSelectionButton == null) return;
            _handSortButton = Instantiate(_cancelSelectionButton, transform);
            _handSortButton.name = "LocalLiteHandSortButton";
            _handSortButton.onClick.RemoveAllListeners();
            _handSortButton.onClick.AddListener(OnHandSortClicked);
            RectTransform rect = _handSortButton.GetComponent<RectTransform>();
            rect.anchorMin = rect.anchorMax = new Vector2(0.5f, 0.5f);
            rect.pivot = new Vector2(0.5f, 0.5f);
            _origHandSortPos = new Vector2(535f, -290f);
            _origHandSortSize = new Vector2(100f, 54f);
            if (IsV3TableActive)
            {
                rect.anchoredPosition = new Vector2(-576f, -324f);
                rect.sizeDelta = new Vector2(104f, 38f);
            }
            else
            {
                rect.anchoredPosition = _origHandSortPos;
                rect.sizeDelta = _origHandSortSize;
            }
            // The cancel template can already be disabled when the table binds before Start.
            SetButtonActive(_handSortButton, true);
            UpdateHandSortLabel();
        }

        public void OnHandSortClicked()
        {
            if (_handSortButton == null || !ConsumeInputLifecycle(_handSortButton.gameObject)) return;
            _autoSortHand = !_autoSortHand;
            if (Application.platform == RuntimePlatform.WindowsPlayer)
            {
                PlayerPrefs.SetInt(AutoSortHandPreferenceKey, _autoSortHand ? 1 : 0);
                PlayerPrefs.Save();
            }
            ResetLiteDoubleClick();
            ClearArmedV3Slot();
            UpdateHandSortLabel();
            if (_latestView != null) RenderOwnHand(_latestView);
        }

        private void UpdateHandSortLabel() =>
            SetActionLabel(_handSortButton, _autoSortHand ? "理牌：开" : "理牌：关");

        private bool TryGetDisplayedClosedTile(int index, out uint tileId)
        {
            tileId = 0;
            if (index < 0 || index >= _displayedClosedTiles.Count || _latestView?.Own == null) return false;
            uint displayed = _displayedClosedTiles[index];
            for (int i = 0; i < _latestView.Own.ClosedTiles.Count; i++)
            {
                if (_latestView.Own.ClosedTiles[i] != displayed) continue;
                tileId = displayed;
                return true;
            }
            return false;
        }

        private void WireControlButtons()
        {
            if (_claimControlButton != null)
            {
                _claimControlButton.onClick.AddListener(OnClaimControlClicked);
            }
            if (_releaseControlButton != null)
            {
                _releaseControlButton.onClick.AddListener(OnReleaseControlClicked);
            }

            SetControlButtons(visible: false, claimInteractable: false, releaseInteractable: false);
            SetControlStatus(string.Empty);
        }

        private void ClearArmedV3Slot()
        {
            _armedV3SlotIndex = -1;
            _armedV3SlotTileId = 0;
            _armedV3RoundId = null;
            _armedV3DecisionId = null;
            _armedV3ControlEpoch = null;
            _armedV3TileMarkOpen = false;
            _armedV3BeamSwapOpen = false;
            _armedV3BeamBinding = string.Empty;
        }

        private bool TryResolveV3SlotTileId(int slotIndex, out uint tileId)
        {
            tileId = 0;
            if (_latestView?.Own == null) return false;
            if (slotIndex >= 0 && slotIndex < _displayedClosedTiles.Count)
            {
                return TryGetDisplayedClosedTile(slotIndex, out tileId);
            }
            if (slotIndex == _displayedClosedTiles.Count && _latestView.Own.DrawnTileId.HasValue)
            {
                tileId = _latestView.Own.DrawnTileId.Value;
                return true;
            }
            return false;
        }

        private void OnV3OwnTileSlotPointerDown(int slotIndex)
        {
            if (_latestView?.Own == null || !TryResolveV3SlotTileId(slotIndex, out uint tileId))
            {
                ClearArmedV3Slot();
                return;
            }

            _armedV3SlotIndex = slotIndex;
            _armedV3SlotTileId = tileId;
            _armedV3RoundId = _latestView.Identity.RoundId;
            _armedV3DecisionId = _latestView.Own.Decision?.DecisionId;
            _armedV3ControlEpoch = _latestView.Own.Control?.ControlEpoch;
            _armedV3TileMarkOpen = _tileMarkDialog != null && _tileMarkDialog.activeSelf;
            _armedV3BeamSwapOpen = IsBeamChoiceOpen;
            _armedV3BeamBinding = BeamSwapPresentationPolicy.BindingKey(_latestView);
        }

        private void InvalidateArmedV3SlotIfContextChanged(PlayerTableViewState nextView)
        {
            if (_armedV3SlotIndex < 0) return;
            if (nextView.Own == null ||
                !nextView.Identity.IsPrivateAuthorized ||
                !string.Equals(_armedV3RoundId, nextView.Identity.RoundId, StringComparison.Ordinal) ||
                !string.Equals(_armedV3DecisionId, nextView.Own.Decision?.DecisionId, StringComparison.Ordinal) ||
                _armedV3ControlEpoch != nextView.Own.Control?.ControlEpoch ||
                !string.Equals(_armedV3BeamBinding, BeamSwapPresentationPolicy.BindingKey(nextView), StringComparison.Ordinal))
            {
                ClearArmedV3Slot();
                UiInputLifecycle.Instance.CancelArm();
                return;
            }

            var nextDisplayed = new List<uint>(nextView.Own.ClosedTiles.Count);
            PlayerTableV3Mapper.BuildDisplayedClosedTiles(nextView.Own, IsHandSortEnabled, nextDisplayed);
            bool sameTile = false;
            if (_armedV3SlotIndex >= 0 && _armedV3SlotIndex < nextDisplayed.Count)
            {
                sameTile = nextDisplayed[_armedV3SlotIndex] == _armedV3SlotTileId;
            }
            else if (_armedV3SlotIndex == nextDisplayed.Count && nextView.Own.DrawnTileId.HasValue)
            {
                sameTile = nextView.Own.DrawnTileId.Value == _armedV3SlotTileId;
            }

            if (!sameTile)
            {
                ClearArmedV3Slot();
                UiInputLifecycle.Instance.CancelArm();
            }
        }

        public void OnV3OwnTileSlotClicked(int slotIndex)
        {
            if (_v3TableView == null || !ConsumeInputLifecycle(_v3TableView.GetOwnSlotObject(slotIndex))) return;
            if (_latestView == null || _latestView.Own == null)
            {
                ClearArmedV3Slot();
                return;
            }

            if (!TryResolveV3SlotTileId(slotIndex, out uint tileId))
            {
                ClearArmedV3Slot();
                return;
            }

            if (_armedV3SlotIndex >= 0)
            {
                bool tileMarkOpen = _tileMarkDialog != null && _tileMarkDialog.activeSelf;
                bool beamSwapOpen = IsBeamChoiceOpen;
                bool samePress = _armedV3SlotIndex == slotIndex &&
                                 _armedV3SlotTileId == tileId &&
                                 string.Equals(_armedV3RoundId, _latestView.Identity.RoundId, StringComparison.Ordinal) &&
                                 string.Equals(_armedV3DecisionId, _latestView.Own.Decision?.DecisionId, StringComparison.Ordinal) &&
                                 _armedV3ControlEpoch == _latestView.Own.Control?.ControlEpoch &&
                                 string.Equals(_armedV3BeamBinding, BeamSwapPresentationPolicy.BindingKey(_latestView), StringComparison.Ordinal) &&
                                 _armedV3TileMarkOpen == tileMarkOpen &&
                                 _armedV3BeamSwapOpen == beamSwapOpen;
                ClearArmedV3Slot();
                if (!samePress)
                {
                    ResetLiteDoubleClick();
                    RenderOwnHand(_latestView);
                    UpdateStatusText("牌局或槽位已更新，请重新点击目标牌");
                    return;
                }
            }

            HandleOwnHandTileClicked(tileId);
        }

        public void OnHandTileClicked(int index)
        {
            if (index < 0 || index >= _handTileButtons.Length ||
                !ConsumeInputLifecycle(_handTileButtons[index]?.gameObject)) return;
            if (_latestView == null || _latestView.Own == null) return;
            if (!TryGetDisplayedClosedTile(index, out uint tileId)) return;
            HandleOwnHandTileClicked(tileId);
        }

        private bool CanToggleTileMarkTile(PlayerOwnState own, uint tileId)
        {
            if (own.Control != null && own.Control.ControlledByComputer) return false;
            if (IsCurrentDecisionExpired(_latestView) || _interactionState.Pending != null) return false;
            var mark = own.Cheat?.TileMark;
            if (mark == null || mark.SelectableTileIds.Count == 0) return false;
            for (int i = 0; i < mark.SelectableTileIds.Count; i++)
            {
                if (mark.SelectableTileIds[i] == tileId) return true;
            }
            return false;
        }

        private void HandleOwnHandTileClicked(uint tileId)
        {
            if (_latestView == null || _latestView.Own == null) return;

            if (_tileMarkDialog != null && _tileMarkDialog.activeSelf)
            {
                ResetLiteDoubleClick();
                if (!CanToggleTileMarkTile(_latestView.Own, tileId))
                {
                    UpdateStatusText("该牌不在当前可落汗候选中");
                    RenderOwnHand(_latestView);
                    return;
                }
                _tileMarkSelectionRoundId = _latestView.Identity.RoundId;
                _tileMarkSelectionDecisionId = _latestView.Own.Decision?.DecisionId;
                _tileMarkSelectionEpoch = _latestView.Own.Decision?.ControlEpoch;
                ToggleTileMarkTile(tileId);
                RenderOwnHand(_latestView);
                return;
            }

            if (IsBeamChoiceOpen)
            {
                ResetLiteDoubleClick();
                if (IsV3TableActive && _latestView.Own.LocalWallPositions == null) return;
                var beam = _latestView.Own.Cheat?.BeamSwap;
                if (beam == null || tileId == _latestView.Own.DrawnTileId || tileId == beam.DrawnTileId ||
                    !beam.SelectableHandTileIds.Contains(tileId)) return;
                _selectedBeamHandTile = _selectedBeamHandTile == tileId ? null : tileId;
                UpdateBeamSwapStatus();
                RenderOwnHand(_latestView);
                return;
            }

            if (IsV3TableActive && _latestView.Own.Cheat?.BeamSwap != null) return;

            if (_riichiDeclarationMode)
            {
                PlayerLegalActionState? riichiCandidate = FindRiichiCandidateForTile(tileId);
                if (riichiCandidate == null)
                {
                    UpdateStatusText("该牌不能作为立直宣言牌");
                    RenderOwnHand(_latestView);
                    RenderActionButtons(_latestView);
                    return;
                }

                TableInteractionOutcome outcome = _interactionState.SelectAction(riichiCandidate);
                if (!outcome.Accepted)
                {
                    UpdateStatusText($"立直宣言选择失败: {FormatRejection(outcome.Code)}");
                    RenderOwnHand(_latestView);
                    RenderActionButtons(_latestView);
                    return;
                }

                RenderOwnHand(_latestView);
                RenderActionButtons(_latestView);
                MaybeSubmitLiteDoubleClick(tileId);
                return;
            }

            if (TrySelectConfirmedDiscardTile(tileId))
            {
                RenderOwnHand(_latestView);
                RenderActionButtons(_latestView);
                MaybeSubmitLiteDoubleClick(tileId);
            }
            else
            {
                RenderOwnHand(_latestView);
                RenderActionButtons(_latestView);
            }
        }

        private bool IsConfirmedRiichiCandidate(uint tileId) => FindRiichiCandidateForTile(tileId) != null;

        private PlayerLegalActionState? FindRiichiCandidateForTile(uint tileId)
        {
            PlayerDecisionState? decision = _latestView?.Own?.Decision;
            if (decision == null)
            {
                return null;
            }

            IReadOnlyList<PlayerLegalActionState> candidates = decision.Candidates;
            for (int i = 0; i < candidates.Count; i++)
            {
                PlayerLegalActionState candidate = candidates[i];
                if (candidate.Action != PlayerActionKind.DeclareRiichi)
                {
                    continue;
                }

                IReadOnlyList<uint> tiles = candidate.TileIds;
                for (int t = 0; t < tiles.Count; t++)
                {
                    if (tiles[t] == tileId)
                    {
                        return candidate;
                    }
                }
            }

            return null;
        }

        /// <summary>
        /// True only when the entity is one of the authority-confirmed discard candidates in
        /// the current private decision. The hand can legitimately change under an already
        /// confirmed decision (for example SleeveBloom SECOND swaps the drawn entity), so a
        /// rendered hand/drawn tile is not automatically selectable.
        /// </summary>
        private bool IsConfirmedDiscardCandidate(uint tileId)
        {
            PlayerDecisionState? decision = _latestView?.Own?.Decision;
            if (decision == null)
            {
                return false;
            }

            IReadOnlyList<PlayerLegalActionState> candidates = decision.Candidates;
            for (int i = 0; i < candidates.Count; i++)
            {
                PlayerLegalActionState candidate = candidates[i];
                if (candidate.Action != PlayerActionKind.DiscardTile)
                {
                    continue;
                }

                IReadOnlyList<uint> tiles = candidate.TileIds;
                for (int t = 0; t < tiles.Count; t++)
                {
                    if (tiles[t] == tileId)
                    {
                        return true;
                    }
                }
            }

            return false;
        }

        private bool TrySelectConfirmedDiscardTile(uint tileId)
        {
            if (!IsConfirmedDiscardCandidate(tileId))
            {
                UpdateStatusText("该牌不在当前合法出牌候选中，请选择已确认的手牌");
                return false;
            }

            TableInteractionOutcome outcome = _interactionState.SelectDiscardTile(tileId);
            if (!outcome.Accepted)
            {
                UpdateStatusText($"出牌选择失败: {FormatRejection(outcome.Code)}");
                return false;
            }

            return true;
        }

        public void OnDrawnTileClicked()
        {
            if (!ConsumeInputLifecycle(_drawnTileButton?.gameObject)) return;
            if (_latestView == null || _latestView.Own == null || !_latestView.Own.DrawnTileId.HasValue) return;

            HandleOwnHandTileClicked(_latestView.Own.DrawnTileId.Value);
        }

        private void MaybeSubmitLiteDoubleClick(uint tileId)
        {
            if (!LocalLiteRunContext.Enabled || _latestView?.Own?.Decision == null) return;
            string decisionId = _latestView.Own.Decision.DecisionId;
            float now = Time.unscaledTime;
            bool secondClick = _lastLiteClickedTile == tileId &&
                               string.Equals(_lastLiteClickDecisionId, decisionId, StringComparison.Ordinal) &&
                               now >= _lastLiteClickAt && now - _lastLiteClickAt <= 0.38f;
            _lastLiteClickedTile = secondClick ? null : tileId;
            _lastLiteClickDecisionId = secondClick ? null : decisionId;
            _lastLiteClickAt = now;
            if (secondClick) SubmitCurrentAction();
        }

        private void ResetLiteDoubleClick()
        {
            _lastLiteClickedTile = null;
            _lastLiteClickDecisionId = null;
        }

        public void OnCancelSelectionClicked()
        {
            if (!ConsumeInputLifecycle(_cancelSelectionButton?.gameObject)) return;
            _riichiDeclarationMode = false;
            ResetLiteDoubleClick();
            _interactionState.ClearSelection();
            if (_latestView != null)
            {
                RenderOwnHand(_latestView);
                RenderActionButtons(_latestView);
            }
        }

        public void OnDiscardButtonClicked()
        {
            if (!ConsumeInputLifecycle(_discardButton?.gameObject)) return;
            bool allowingRiichiConfirm = IsV3TableActive &&
                                         _riichiDeclarationMode &&
                                         _interactionState.Selection.Kind == TableSelectionKind.Action &&
                                         _interactionState.Selection.Action?.Action == PlayerActionKind.DeclareRiichi;
            if (LocalLiteRunContext.Enabled &&
                !allowingRiichiConfirm &&
                (_latestView == null || FindDrawOption(_latestView) == null))
            {
                return;
            }
            SubmitCurrentAction();
        }

        private void SubmitCurrentAction()
        {
            if (_latestView == null) return;

            var ownerContext = BuildOwnerContext();
            if (ownerContext == null) return;

            TableIntentKind intent = TableIntentKind.SubmitAction;
            PlayerLegalActionState? draw = FindDrawOption(_latestView);
            if (draw != null)
            {
                if (_sleeveBeforeDraw)
                    intent = TableIntentKind.SubmitSleeveBloom;
                else if (!_interactionState.SelectAction(draw).Accepted)
                    return;
            }

            var outcome = _interactionState.BuildIntent(intent, ownerContext);
            if (outcome.Accepted && outcome.Intent != null)
            {
                if (draw != null) _sleeveBeforeDraw = false;
                _riichiDeclarationMode = false;
                SubmitIntentAsync(outcome.Intent);
                RefreshInteractionUi(_latestView);
            }
            else
            {
                _interactionState.ClearSelection();
                ResetLiteDoubleClick();
                RefreshInteractionUi(_latestView);
                UpdateStatusText($"打牌无法提交: {FormatRejection(outcome.Code)}");
            }
        }

        public void OnSpecialActionButtonClicked()
        {
            if (!ConsumeInputLifecycle(_specialActionButton?.gameObject)) return;
            if (_latestView == null || _latestView.Own?.Decision == null) return;

            var candidates = _latestView.Own.Decision.Candidates;
            for (int i = 0; i < candidates.Count; i++)
            {
                if (candidates[i].Action == PlayerActionKind.DeclareAgariYame)
                {
                    TriggerActionKind(PlayerActionKind.DeclareAgariYame);
                    return;
                }
            }
            TriggerActionKind(PlayerActionKind.DeclareAbortiveDraw);
        }

        public void OnActionButtonClicked(PlayerActionKind kind)
        {
            GameObject? btnTarget = kind switch
            {
                PlayerActionKind.DeclareChi => _chiButton?.gameObject,
                PlayerActionKind.DeclarePon => _ponButton?.gameObject,
                PlayerActionKind.DeclareKan => _kanButton?.gameObject,
                PlayerActionKind.DeclareRiichi => _riichiButton?.gameObject,
                PlayerActionKind.DeclareTsumo => _tsumoButton?.gameObject,
                PlayerActionKind.DeclareRon => _ronButton?.gameObject,
                PlayerActionKind.Pass => _passButton?.gameObject,
                PlayerActionKind.DeclareAbortiveDraw => _specialActionButton?.gameObject,
                PlayerActionKind.DeclareAgariYame => _specialActionButton?.gameObject,
                _ => null
            };
            if (!ConsumeInputLifecycle(btnTarget)) return;
            TriggerActionKind(kind);
        }

        private void TriggerActionKind(PlayerActionKind kind)
        {
            if (_latestView == null || _latestView.Own?.Decision == null) return;
            if (_latestView.Own.Control != null && _latestView.Own.Control.ControlledByComputer) return;
            if (_latestView.Paused || AnimationsSuspended || HasPendingControl() || _interactionState.Pending != null) return;
            if (IsCurrentDecisionExpired(_latestView)) return;

            var matching = new List<PlayerLegalActionState>();
            var candidates = _latestView.Own.Decision.Candidates;
            for (int i = 0; i < candidates.Count; i++)
            {
                var action = candidates[i];
                if (action.Action == kind)
                {
                    matching.Add(action);
                }
            }

            if (matching.Count == 0) return;

            if (kind == PlayerActionKind.DeclareRiichi &&
                IsV3TableActive &&
                matching.Exists(a => a.TileIds.Count > 0))
            {
                if (_riichiDeclarationMode)
                {
                    _riichiDeclarationMode = false;
                    ResetLiteDoubleClick();
                    _interactionState.ClearSelection();
                    UpdateStatusText("已取消立直宣言选择");
                    RenderOwnHand(_latestView);
                    RenderActionButtons(_latestView);
                    return;
                }

                CloseCandidateSelectionPanel();
                _riichiDeclarationMode = true;
                ResetLiteDoubleClick();
                uint? preSelected = SelectedHandEntity();
                PlayerLegalActionState? matchedPreselect = preSelected.HasValue
                    ? FindRiichiCandidateForTile(preSelected.Value)
                    : null;
                if (matchedPreselect != null)
                {
                    _interactionState.SelectAction(matchedPreselect);
                }
                else
                {
                    _interactionState.ClearSelection();
                }
                UpdateStatusText("请点选立直牌，再点确认立直");
                RenderOwnHand(_latestView);
                RenderActionButtons(_latestView);
                return;
            }

            // If multiple candidates exist for the same action type (e.g. 2 Chi options or multiple Kans):
            // Present them for explicit player choice! Do not submit immediately!
            if (matching.Count > 1)
            {
                OpenCandidateSelectionPanel(matching);
                return;
            }

            // Exactly one candidate: select and submit
            SubmitSpecificAction(matching[0]);
        }

        private void OpenCandidateSelectionPanel(List<PlayerLegalActionState> options)
        {
            _v3TableView?.CloseWall();
            _presentedActionOptions.Clear();
            _presentedActionOptions.AddRange(options);
            _candidatePageIndex = 0;
            _candidatePageStartIndex = 0;
            PopulateDuplicateCandidateSignatures(_presentedActionOptions, _candidateDuplicateSignatures);

            bool v3Mode = IsV3TableActive;

            if (_candidateSelectionPanel != null)
            {
                _candidateSelectionPanel.SetActive(true);
                if (v3Mode)
                {
                    ConfigureV3CandidatePanelChrome(active: true);
                    _candidateSelectionPanel.transform.SetAsLastSibling();
                }
            }

            if (v3Mode)
            {
                EnsureCandidateOptionButtonPool(Math.Min(V3CandidateSinglePageMax, Math.Max(1, options.Count)));
                EnsureV3CandidatePaginationButtons();
                RenderV3CandidatePage();
                return;
            }

            if (_v3CandidatePrevButton != null) _v3CandidatePrevButton.gameObject.SetActive(false);
            if (_v3CandidateNextButton != null) _v3CandidateNextButton.gameObject.SetActive(false);
            EnsureCandidateOptionButtonPool(options.Count);

            for (int i = 0; i < _candidateOptionButtons.Length; i++)
            {
                var btn = _candidateOptionButtons[i];
                var txt = i < _candidateOptionTexts.Length ? _candidateOptionTexts[i] : null;

                if (i < options.Count)
                {
                    var opt = options[i];
                    string kindLabel = TileTextHelper.FormatCandidateActionKind(opt);
                    string tilesText = TileTextHelper.FormatTileList(opt.TileIds);
                    if (txt != null)
                    {
                        txt.text = $"{kindLabel}: {tilesText}";
                    }

                    if (btn != null)
                    {
                        btn.gameObject.SetActive(true);
                        HideV3CandidateOptionVisuals(btn);
                        if (txt != null) txt.gameObject.SetActive(true);
                        var rt = btn.GetComponent<RectTransform>();
                        if (rt != null)
                        {
                            if (options.Count <= 5)
                            {
                                float x = -220f + (i * 100f);
                                rt.anchoredPosition = new Vector2(x, 0f);
                                rt.sizeDelta = new Vector2(95f, 40f);
                            }
                            else
                            {
                                int col = i % 4;
                                int row = i / 4;
                                float x = -240f + (col * 115f);
                                float y = 18f - (row * 36f);
                                rt.anchoredPosition = new Vector2(x, y);
                                rt.sizeDelta = new Vector2(105f, 32f);
                            }
                        }
                    }
                }
                else
                {
                    if (btn != null)
                    {
                        HideV3CandidateOptionVisuals(btn);
                        btn.gameObject.SetActive(false);
                    }
                    if (txt != null) txt.text = string.Empty;
                }
            }
        }

        private const int V3CandidateSinglePageMax = 7;
        private const int V3CandidatePagedSize = 5;

        private void EnsureCandidateOptionButtonPool(int requiredCount)
        {
            if (_candidateOptionButtons == null || _candidateOptionButtons.Length == 0 || requiredCount <= _candidateOptionButtons.Length)
                return;

            var parent = _candidateOptionButtons[0].transform.parent;
            var newButtons = new List<Button>(_candidateOptionButtons);
            var newTexts = new List<TextMeshProUGUI>(_candidateOptionTexts);
            for (int i = _candidateOptionButtons.Length; i < requiredCount; i++)
            {
                var template = _candidateOptionButtons[0].gameObject;
                var clone = UnityEngine.Object.Instantiate(template, parent);
                clone.name = $"CandidateOption_{i}";
                var btn = clone.GetComponent<Button>();
                var txt = clone.GetComponentInChildren<TextMeshProUGUI>(true);
                int optIdx = i;
                btn.onClick.RemoveAllListeners();
                btn.onClick.AddListener(() => OnCandidateOptionClicked(optIdx));
                newButtons.Add(btn);
                newTexts.Add(txt);
            }
            _candidateOptionButtons = newButtons.ToArray();
            _candidateOptionTexts = newTexts.ToArray();
        }

        private void EnsureV3CandidatePaginationButtons()
        {
            if (_candidateSelectionPanel == null || _cancelCandidateOptionButton == null) return;
            if (_v3CandidatePrevButton == null)
            {
                var prevGo = UnityEngine.Object.Instantiate(_cancelCandidateOptionButton.gameObject, _cancelCandidateOptionButton.transform.parent);
                prevGo.name = "V3CandidatePrevPageButton";
                _v3CandidatePrevButton = prevGo.GetComponent<Button>();
                _v3CandidatePrevButton.onClick.RemoveAllListeners();
                _v3CandidatePrevButton.onClick.AddListener(OnPrevCandidatePageClicked);
                prevGo.SetActive(false);
            }
            if (_v3CandidateNextButton == null)
            {
                var nextGo = UnityEngine.Object.Instantiate(_cancelCandidateOptionButton.gameObject, _cancelCandidateOptionButton.transform.parent);
                nextGo.name = "V3CandidateNextPageButton";
                _v3CandidateNextButton = nextGo.GetComponent<Button>();
                _v3CandidateNextButton.onClick.RemoveAllListeners();
                _v3CandidateNextButton.onClick.AddListener(OnNextCandidatePageClicked);
                nextGo.SetActive(false);
            }
        }

        public void OnPrevCandidatePageClicked()
        {
            if (!ConsumeInputLifecycle(_v3CandidatePrevButton?.gameObject)) return;
            if (_candidatePageIndex <= 0) return;
            _candidatePageIndex--;
            RenderV3CandidatePage();
        }

        public void OnNextCandidatePageClicked()
        {
            if (!ConsumeInputLifecycle(_v3CandidateNextButton?.gameObject)) return;
            int total = _presentedActionOptions.Count;
            if (total <= V3CandidateSinglePageMax) return;
            int pageCount = (total + V3CandidatePagedSize - 1) / V3CandidatePagedSize;
            if (_candidatePageIndex >= pageCount - 1) return;
            _candidatePageIndex++;
            RenderV3CandidatePage();
        }

        private void RenderV3CandidatePage()
        {
            int total = _presentedActionOptions.Count;
            bool paged = total > V3CandidateSinglePageMax;
            int pageSize = paged ? V3CandidatePagedSize : V3CandidateSinglePageMax;
            int pageCount = paged ? Math.Max(1, (total + pageSize - 1) / pageSize) : 1;
            _candidatePageIndex = Math.Max(0, Math.Min(_candidatePageIndex, pageCount - 1));
            _candidatePageStartIndex = _candidatePageIndex * pageSize;

            for (int slotIdx = 0; slotIdx < _candidateOptionButtons.Length; slotIdx++)
            {
                var btn = _candidateOptionButtons[slotIdx];
                var txt = slotIdx < _candidateOptionTexts.Length ? _candidateOptionTexts[slotIdx] : null;
                int optionIndex = _candidatePageStartIndex + slotIdx;
                bool visibleSlot = slotIdx < pageSize && optionIndex < total;

                if (visibleSlot)
                {
                    var opt = _presentedActionOptions[optionIndex];
                    string kindLabel = TileTextHelper.FormatCandidateActionKind(opt);
                    string tilesText = TileTextHelper.FormatTileList(opt.TileIds);
                    string signature = FormatCandidateFaceSignature(opt);
                    bool showEntityBadge = _candidateDuplicateSignatures.Contains(signature);
                    string entitySuffix = showEntityBadge ? $" #{FormatCompactEntityIds(opt.TileIds)}" : string.Empty;
                    if (txt != null)
                    {
                        txt.text = $"{kindLabel}: {tilesText}{entitySuffix}";
                    }

                    if (btn != null)
                    {
                        btn.gameObject.SetActive(true);
                        var rt = btn.GetComponent<RectTransform>();
                        if (rt != null)
                        {
                            rt.anchoredPosition = GetV3CandidateOptionSlot(slotIdx);
                            rt.sizeDelta = new Vector2(124f, 34f);
                        }
                        Image? cardImg = btn.GetComponent<Image>();
                        if (cardImg != null)
                        {
                            cardImg.color = new Color(0.09f, 0.30f, 0.30f, 0.96f);
                        }
                        bool renderedSprites = RenderV3CandidateOptionVisuals(btn, opt, kindLabel, showEntityBadge ? FormatCompactEntityIds(opt.TileIds) : null);
                        if (txt != null)
                        {
                            txt.gameObject.SetActive(!renderedSprites);
                            if (!renderedSprites)
                            {
                                txt.color = Color.white;
                                txt.enableAutoSizing = true;
                                txt.fontSizeMin = 8f;
                                txt.fontSizeMax = 11.5f;
                            }
                        }
                    }
                }
                else
                {
                    if (btn != null)
                    {
                        HideV3CandidateOptionVisuals(btn);
                        btn.gameObject.SetActive(false);
                    }
                    if (txt != null) txt.text = string.Empty;
                }
            }

            if (_v3CandidatePrevButton != null)
            {
                _v3CandidatePrevButton.gameObject.SetActive(paged);
                if (paged)
                {
                    _v3CandidatePrevButton.interactable = _candidatePageIndex > 0;
                    SetActionLabel(_v3CandidatePrevButton, $"上页 {_candidatePageIndex + 1}/{pageCount}");
                    SetRect(_v3CandidatePrevButton.GetComponent<RectTransform>(), new Vector2(-370f, -22f), new Vector2(124f, 34f));
                    SetV3ButtonVisual(_v3CandidatePrevButton, new Color(0.14f, 0.28f, 0.34f, 0.96f));
                    SetV3ActionButtonTypography(_v3CandidatePrevButton);
                }
            }

            if (_v3CandidateNextButton != null)
            {
                _v3CandidateNextButton.gameObject.SetActive(paged);
                if (paged)
                {
                    _v3CandidateNextButton.interactable = _candidatePageIndex < pageCount - 1;
                    SetActionLabel(_v3CandidateNextButton, $"下页 {_candidatePageIndex + 1}/{pageCount}");
                    SetRect(_v3CandidateNextButton.GetComponent<RectTransform>(), new Vector2(-238f, -22f), new Vector2(124f, 34f));
                    SetV3ButtonVisual(_v3CandidateNextButton, new Color(0.14f, 0.28f, 0.34f, 0.96f));
                    SetV3ActionButtonTypography(_v3CandidateNextButton);
                }
            }

            if (_cancelCandidateOptionButton != null)
            {
                _cancelCandidateOptionButton.gameObject.SetActive(true);
                SetActionLabel(_cancelCandidateOptionButton, "取消选项");
                SetRect(_cancelCandidateOptionButton.GetComponent<RectTransform>(), GetV3CandidateCancelSlot(), new Vector2(124f, 34f));
                SetV3ButtonVisual(_cancelCandidateOptionButton, new Color(0.38f, 0.23f, 0.25f, 0.96f));
                SetV3ActionButtonTypography(_cancelCandidateOptionButton);
            }

            if (_latestView != null)
            {
                RenderActionButtons(_latestView);
            }
        }

        private static readonly Vector2[] V3CandidateOptionSlots =
        {
            // Strictly bounded inside open left/right felt pockets |x| in [176..432], y in [-201..-131]
            // relative to screen center, keeping center river, compass, hand, side rivers and side walls clear
            // across 1024x768, 1280x720 and 2560x1080.
            new Vector2(238f, 14f),
            new Vector2(-238f, 14f),
            new Vector2(370f, 14f),
            new Vector2(-370f, 14f),
            new Vector2(238f, -22f),
            new Vector2(-238f, -22f),
            new Vector2(-370f, -22f)
        };

        private static Vector2 GetV3CandidateOptionSlot(int index)
        {
            int clamped = Math.Max(0, Math.Min(index, V3CandidateOptionSlots.Length - 1));
            return V3CandidateOptionSlots[clamped];
        }

        private static Vector2 GetV3CandidateCancelSlot() => new Vector2(370f, -22f);

        private static string FormatCandidateFaceSignature(PlayerLegalActionState option)
        {
            var sb = new StringBuilder(option.Action.ToString());
            sb.Append(':');
            for (int i = 0; i < option.TileIds.Count; i++)
            {
                if (i > 0) sb.Append('-');
                uint id = option.TileIds[i];
                bool red5 = id == 19 || id == 55 || id == 91;
                sb.Append(red5 ? 'r' : 'n').Append(id / 4);
            }
            return sb.ToString();
        }

        private static string FormatCompactEntityIds(IReadOnlyList<uint> tileIds)
        {
            var sb = new StringBuilder();
            for (int i = 0; i < tileIds.Count; i++)
            {
                if (i > 0) sb.Append(',');
                sb.Append(tileIds[i]);
            }
            return sb.ToString();
        }

        private static void PopulateDuplicateCandidateSignatures(IReadOnlyList<PlayerLegalActionState> options, HashSet<string> duplicates)
        {
            duplicates.Clear();
            var seen = new HashSet<string>(StringComparer.Ordinal);
            for (int i = 0; i < options.Count; i++)
            {
                string sig = FormatCandidateFaceSignature(options[i]);
                if (!seen.Add(sig))
                {
                    duplicates.Add(sig);
                }
            }
        }

        private void EnsureV3CandidateBlocker()
        {
            if (_v3CandidateBlocker != null || _candidateSelectionPanel == null) return;
            var blocker = new GameObject("V3CandidateInputBlocker", typeof(RectTransform), typeof(Image));
            blocker.transform.SetParent(_candidateSelectionPanel.transform, false);
            blocker.transform.SetAsFirstSibling();
            var rt = (RectTransform)blocker.transform;
            rt.anchorMin = new Vector2(0.5f, 0.5f);
            rt.anchorMax = new Vector2(0.5f, 0.5f);
            rt.anchoredPosition = new Vector2(0f, 162f);
            rt.sizeDelta = new Vector2(4000f, 4000f);
            var img = blocker.GetComponent<Image>();
            img.color = new Color(0.02f, 0.06f, 0.10f, 0.18f);
            img.raycastTarget = true;
            _v3CandidateBlocker = blocker;
        }

        private void ConfigureV3CandidatePanelChrome(bool active)
        {
            if (_candidateSelectionPanel == null) return;
            var rt = _candidateSelectionPanel.GetComponent<RectTransform>();
            var bg = _candidateSelectionPanel.GetComponent<Image>();
            if (active)
            {
                if (rt != null)
                {
                    rt.anchoredPosition = new Vector2(0f, -162f);
                    rt.sizeDelta = new Vector2(880f, 76f);
                }
                if (bg != null)
                {
                    bg.color = new Color(0f, 0f, 0f, 0f);
                    bg.raycastTarget = false;
                }
                EnsureV3CandidateBlocker();
                if (_v3CandidateBlocker != null)
                {
                    _v3CandidateBlocker.SetActive(true);
                    _v3CandidateBlocker.transform.SetAsFirstSibling();
                }
            }
            else
            {
                if (_v3CandidateBlocker != null) _v3CandidateBlocker.SetActive(false);
                if (_v3OriginalGeometryCaptured)
                {
                    SetRect(rt, _origCandidatePanelPos, _origCandidatePanelSize);
                    if (bg != null && _origCandidatePanelColorCaptured)
                    {
                        bg.color = _origCandidatePanelColor;
                        bg.raycastTarget = true;
                    }
                }
            }
        }

        private bool RenderV3CandidateOptionVisuals(Button button, PlayerLegalActionState option, string kindLabel, string? entityTag)
        {
            int count = Math.Min(4, option.TileIds.Count);
            if (count <= 0)
            {
                HideV3CandidateOptionVisuals(button);
                return false;
            }

            Sprite?[] sprites = new Sprite?[count];
            for (int i = 0; i < count; i++)
            {
                sprites[i] = TileFaceSprites.Get(option.TileIds[i]);
                if (sprites[i] == null)
                {
                    HideV3CandidateOptionVisuals(button);
                    return false;
                }
            }

            Transform? rowTr = button.transform.Find("V3CandidateTilesRow");
            GameObject rowGo = rowTr != null
                ? rowTr.gameObject
                : new GameObject("V3CandidateTilesRow", typeof(RectTransform));
            if (rowTr == null) rowGo.transform.SetParent(button.transform, false);
            var rowRt = (RectTransform)rowGo.transform;
            rowRt.anchorMin = Vector2.zero;
            rowRt.anchorMax = Vector2.one;
            rowRt.offsetMin = Vector2.zero;
            rowRt.offsetMax = Vector2.zero;
            rowGo.SetActive(true);

            TMP_FontAsset? referenceFont = (_candidateOptionTexts != null && _candidateOptionTexts.Length > 0 && _candidateOptionTexts[0] != null)
                ? _candidateOptionTexts[0].font
                : (_roundStatusText != null ? _roundStatusText.font : null);

            Transform? kindTr = rowGo.transform.Find("V3CardKindLabel");
            TextMeshProUGUI kindText;
            if (kindTr == null)
            {
                var kindGo = new GameObject("V3CardKindLabel");
                kindGo.SetActive(false);
                kindGo.AddComponent<RectTransform>();
                kindGo.transform.SetParent(rowGo.transform, false);
                kindText = kindGo.AddComponent<TextMeshProUGUI>();
                if (referenceFont != null) kindText.font = referenceFont;
                kindGo.SetActive(true);
            }
            else
            {
                kindText = kindTr.GetComponent<TextMeshProUGUI>();
            }

            if (referenceFont != null && kindText.font == null)
            {
                kindText.font = referenceFont;
            }
            var kindRt = kindText.rectTransform;
            kindRt.anchorMin = new Vector2(0f, 0.5f);
            kindRt.anchorMax = new Vector2(0f, 0.5f);
            kindRt.pivot = new Vector2(0f, 0.5f);
            kindRt.anchoredPosition = new Vector2(4f, 0f);
            kindRt.sizeDelta = new Vector2(32f, 28f);
            kindText.text = kindLabel;
            kindText.color = new Color(1f, 0.92f, 0.65f, 1f);
            kindText.fontStyle = FontStyles.Bold;
            kindText.alignment = TextAlignmentOptions.Center;
            kindText.enableAutoSizing = true;
            kindText.fontSizeMin = 8.5f;
            kindText.fontSizeMax = 11.5f;
            kindText.overflowMode = TextOverflowModes.Truncate;
            kindText.raycastTarget = false;
            kindText.gameObject.SetActive(true);

            float areaStart = 37f;
            float tileW = count >= 4 ? 18f : 21f;
            float tileH = !string.IsNullOrEmpty(entityTag) ? 20f : (count >= 4 ? 26f : 27f);
            float tileY = !string.IsNullOrEmpty(entityTag) ? 4f : 0f;
            float gap = count >= 4 ? 1.5f : 3f;
            float totalW = count * tileW + (count - 1) * gap;
            float availW = 124f - areaStart - 4f;
            float startX = areaStart + Math.Max(0f, (availW - totalW) * 0.5f);

            for (int i = 0; i < 4; i++)
            {
                string slotName = $"V3CandidateTile_{i}";
                Transform? tileTr = rowGo.transform.Find(slotName);
                if (i >= count)
                {
                    if (tileTr != null) tileTr.gameObject.SetActive(false);
                    continue;
                }

                uint tileId = option.TileIds[i];
                bool isRedFive = tileId == 19 || tileId == 55 || tileId == 91;

                GameObject tileBgGo = tileTr != null
                    ? tileTr.gameObject
                    : new GameObject(slotName, typeof(RectTransform), typeof(Image));
                if (tileTr == null) tileBgGo.transform.SetParent(rowGo.transform, false);
                var tileRt = (RectTransform)tileBgGo.transform;
                tileRt.anchorMin = new Vector2(0f, 0.5f);
                tileRt.anchorMax = new Vector2(0f, 0.5f);
                tileRt.pivot = new Vector2(0f, 0.5f);
                tileRt.anchoredPosition = new Vector2(startX + i * (tileW + gap), tileY);
                tileRt.sizeDelta = new Vector2(tileW, tileH);

                Image bgImg = tileBgGo.GetComponent<Image>();
                bgImg.color = isRedFive
                    ? new Color(1f, 0.93f, 0.91f, 1f)
                    : new Color(0.99f, 0.985f, 0.955f, 1f);
                bgImg.raycastTarget = false;

                Transform? faceTr = tileBgGo.transform.Find("Face");
                GameObject faceGo = faceTr != null
                    ? faceTr.gameObject
                    : new GameObject("Face", typeof(RectTransform), typeof(Image));
                if (faceTr == null) faceGo.transform.SetParent(tileBgGo.transform, false);
                var faceRt = (RectTransform)faceGo.transform;
                faceRt.anchorMin = Vector2.zero;
                faceRt.anchorMax = Vector2.one;
                faceRt.offsetMin = new Vector2(1.5f, 1.5f);
                faceRt.offsetMax = new Vector2(-1.5f, -1.5f);
                Image faceImg = faceGo.GetComponent<Image>();
                faceImg.sprite = sprites[i];
                faceImg.preserveAspect = true;
                faceImg.color = Color.white;
                faceImg.raycastTarget = false;
                faceGo.SetActive(true);

                Transform? redTr = tileBgGo.transform.Find("V3RedFiveMark");
                if (isRedFive)
                {
                    GameObject redGo = redTr != null
                        ? redTr.gameObject
                        : new GameObject("V3RedFiveMark", typeof(RectTransform), typeof(Image));
                    if (redTr == null) redGo.transform.SetParent(tileBgGo.transform, false);
                    var redRt = (RectTransform)redGo.transform;
                    redRt.anchorMin = new Vector2(1f, 1f);
                    redRt.anchorMax = new Vector2(1f, 1f);
                    redRt.pivot = new Vector2(1f, 1f);
                    redRt.anchoredPosition = new Vector2(-1f, -1f);
                    redRt.sizeDelta = new Vector2(5f, 5f);
                    Image redImg = redGo.GetComponent<Image>();
                    redImg.color = new Color(0.86f, 0.16f, 0.16f, 1f);
                    redImg.raycastTarget = false;
                    redGo.SetActive(true);
                }
                else if (redTr != null)
                {
                    redTr.gameObject.SetActive(false);
                }

                tileBgGo.SetActive(true);
            }

            Transform? entityTr = rowGo.transform.Find("V3CardEntityLabel");
            if (!string.IsNullOrEmpty(entityTag))
            {
                TextMeshProUGUI entityText;
                if (entityTr == null)
                {
                    var entityGo = new GameObject("V3CardEntityLabel");
                    entityGo.SetActive(false);
                    entityGo.AddComponent<RectTransform>();
                    entityGo.transform.SetParent(rowGo.transform, false);
                    entityText = entityGo.AddComponent<TextMeshProUGUI>();
                    if (referenceFont != null) entityText.font = referenceFont;
                    entityGo.SetActive(true);
                }
                else
                {
                    entityText = entityTr.GetComponent<TextMeshProUGUI>();
                }
                if (referenceFont != null && entityText.font == null) entityText.font = referenceFont;
                var entityRt = entityText.rectTransform;
                entityRt.anchorMin = new Vector2(0f, 0f);
                entityRt.anchorMax = new Vector2(1f, 0f);
                entityRt.pivot = new Vector2(0.5f, 0f);
                entityRt.anchoredPosition = new Vector2(16f, 0.5f);
                entityRt.sizeDelta = new Vector2(-38f, 11f);
                entityText.text = "#" + entityTag;
                entityText.color = new Color(0.86f, 0.95f, 1f, 0.95f);
                entityText.fontSize = 8.5f;
                entityText.enableAutoSizing = true;
                entityText.fontSizeMin = 6.5f;
                entityText.fontSizeMax = 8.5f;
                entityText.alignment = TextAlignmentOptions.Center;
                entityText.overflowMode = TextOverflowModes.Truncate;
                entityText.raycastTarget = false;
                entityText.gameObject.SetActive(true);
            }
            else if (entityTr != null)
            {
                entityTr.gameObject.SetActive(false);
            }

            return true;
        }

        private static void HideV3CandidateOptionVisuals(Button button)
        {
            Transform? rowTr = button.transform.Find("V3CandidateTilesRow");
            if (rowTr != null)
            {
                rowTr.gameObject.SetActive(false);
            }
        }

        public void OnCancelCandidateOptionClicked()
        {
            if (!ConsumeInputLifecycle(_cancelCandidateOptionButton?.gameObject)) return;
            CloseCandidateSelectionPanel();
            if (_latestView != null)
            {
                RenderActionButtons(_latestView);
            }
        }

        public void CloseCandidateSelectionPanel()
        {
            if (_v3CandidateBlocker != null)
            {
                _v3CandidateBlocker.SetActive(false);
            }
            if (_v3CandidatePrevButton != null) _v3CandidatePrevButton.gameObject.SetActive(false);
            if (_v3CandidateNextButton != null) _v3CandidateNextButton.gameObject.SetActive(false);
            if (_candidateSelectionPanel != null)
            {
                _candidateSelectionPanel.SetActive(false);
            }
            if (_candidateOptionButtons != null)
            {
                for (int i = 0; i < _candidateOptionButtons.Length; i++)
                {
                    if (_candidateOptionButtons[i] != null)
                    {
                        HideV3CandidateOptionVisuals(_candidateOptionButtons[i]);
                    }
                }
            }
            _candidatePageIndex = 0;
            _candidatePageStartIndex = 0;
            _candidateDuplicateSignatures.Clear();
            _presentedActionOptions.Clear();
        }

        public void OnCandidateOptionClicked(int index)
        {
            var btn = (_candidateOptionButtons != null && index >= 0 && index < _candidateOptionButtons.Length) ? _candidateOptionButtons[index]?.gameObject : null;
            if (!ConsumeInputLifecycle(btn)) return;

            int optionIndex = IsV3TableActive ? _candidatePageStartIndex + index : index;
            if (optionIndex < 0 || optionIndex >= _presentedActionOptions.Count) return;
            var action = _presentedActionOptions[optionIndex];
            CloseCandidateSelectionPanel();
            SubmitSpecificAction(action);
        }

        private void SubmitSpecificAction(PlayerLegalActionState action)
        {
            if (_latestView == null) return;
            var ownerContext = BuildOwnerContext();
            if (ownerContext == null) return;

            var selectOutcome = _interactionState.SelectAction(action);
            if (!selectOutcome.Accepted)
            {
                UpdateStatusText($"操作选择失败: {FormatRejection(selectOutcome.Code)}");
                return;
            }

            var outcome = _interactionState.BuildIntent(TableIntentKind.SubmitAction, ownerContext);
            if (outcome.Accepted && outcome.Intent != null)
            {
                _riichiDeclarationMode = false;
                SubmitIntentAsync(outcome.Intent);
                RefreshInteractionUi(_latestView);
            }
            else
            {
                UpdateStatusText($"操作无法提交: {FormatRejection(outcome.Code)}");
            }
        }

        private int MarkSize => _latestView?.Own?.Cheat?.TileMark?.RequiredTiles ?? 3;

        public void OpenTileMarkDialog()
        {
            if (!ConsumeInputLifecycle(_tileMarkButton?.gameObject)) return;
            _tileMarkSelectedTiles.Clear();
            _tileMarkSelectionRoundId = _latestView?.Identity.RoundId;
            _tileMarkSelectionDecisionId = _latestView?.Own?.Decision?.DecisionId;
            _tileMarkSelectionEpoch = _latestView?.Own?.Decision?.ControlEpoch;
            if (_tileMarkDialog != null)
            {
                _tileMarkDialog.SetActive(true);
                var title = _tileMarkDialog.transform.Find("TMTitle")?.GetComponent<TextMeshProUGUI>();
                if (title != null) title.text = $"落汗（选 {MarkSize} 张）";
                if (IsV3TableActive) ConfigureV3TileMarkDialogChrome(active: true);
            }
            UpdateTileMarkStatus();
            if (_latestView != null) RenderOwnHand(_latestView);
        }

        public void CloseTileMarkDialog()
        {
            _tileMarkSelectedTiles.Clear();
            _tileMarkSelectionRoundId = null;
            _tileMarkSelectionDecisionId = null;
            _tileMarkSelectionEpoch = null;
            if (_tileMarkDialog != null) _tileMarkDialog.SetActive(false);
            if (_latestView != null) RenderOwnHand(_latestView);
        }

        private void ToggleTileMarkTile(uint tileId)
        {
            if (_tileMarkSelectedTiles.Contains(tileId))
            {
                _tileMarkSelectedTiles.Remove(tileId);
            }
            else if (_tileMarkSelectedTiles.Count < MarkSize)
            {
                _tileMarkSelectedTiles.Add(tileId);
            }
            UpdateTileMarkStatus();
        }

        private void UpdateTileMarkStatus()
        {
            if (_tileMarkStatusText != null)
            {
                var sb = new StringBuilder();
                if (IsV3TableActive)
                {
                    int activeMarks = CountActiveMarkedTiles(_latestView?.Own?.Cheat?.TileMark);
                    sb.Append($"落汗  {_tileMarkSelectedTiles.Count}/{MarkSize}     已标记 {activeMarks}/12     消耗 10 点     ");
                }
                else
                {
                    sb.Append($"已选牌 ({_tileMarkSelectedTiles.Count}/{MarkSize}): ");
                }
                for (int i = 0; i < _tileMarkSelectedTiles.Count; i++)
                {
                    sb.Append($"{TileTextHelper.FormatTile(_tileMarkSelectedTiles[i])} ");
                }
                _tileMarkStatusText.text = sb.ToString();
            }

            if (_confirmTileMarkButton != null)
            {
                _confirmTileMarkButton.interactable = _tileMarkSelectedTiles.Count == MarkSize;
                if (IsV3TableActive) V3CommandPlate.Style(_confirmTileMarkButton, PlateKind.Jade, 17);
            }
        }

        public void OnConfirmTileMarkClicked()
        {
            if (!ConsumeInputLifecycle(_confirmTileMarkButton?.gameObject)) return;
            if (_tileMarkSelectedTiles.Count != MarkSize || _latestView == null) return;

            ulong? currentEpoch = _latestView?.Own?.Decision?.ControlEpoch;
            string? currentDecisionId = _latestView?.Own?.Decision?.DecisionId;
            string? currentRoundId = _latestView?.Identity.RoundId;

            if (_tileMarkSelectionEpoch != currentEpoch ||
                _tileMarkSelectionDecisionId != currentDecisionId ||
                _tileMarkSelectionRoundId != currentRoundId ||
                currentEpoch == null)
            {
                UpdateStatusText("落汗选择已在决策代次变更时失效，请重新选择");
                _tileMarkSelectedTiles.Clear();
                CloseTileMarkDialog();
                return;
            }

            var ownerContext = BuildOwnerContext();
            if (ownerContext == null) return;

            var selectOutcome = _interactionState.SelectTileMark(_tileMarkSelectedTiles);
            if (!selectOutcome.Accepted)
            {
                UpdateStatusText($"落汗选择失败: {FormatRejection(selectOutcome.Code)}");
                return;
            }

            var outcome = _interactionState.BuildIntent(TableIntentKind.SubmitTileMark, ownerContext);
            if (outcome.Accepted && outcome.Intent != null)
            {
                var capture = new MarkMotionReceipt
                {
                    Request = outcome.Intent.Command.RequestId.Value,
                    Identity = _latestView.Identity,
                    ControlEpoch = currentEpoch.Value
                };
                foreach (uint id in _tileMarkSelectedTiles) capture.Tiles.Add(id);
                if (_latestView.Own?.Cheat?.TileMark != null)
                    foreach (PlayerTileMarkGroupState group in _latestView.Own.Cheat.TileMark.Groups) capture.PreviousGroups.Add(group.GroupId);
                _markMotionReceipt = capture;
                SubmitIntentAsync(outcome.Intent);
                CloseTileMarkDialog();
            }
            else
            {
                UpdateStatusText($"落汗无法提交: {FormatRejection(outcome.Code)}");
            }
        }

        private void TryStartMarkMotion()
        {
            MarkMotionReceipt? pending = _markMotionReceipt;
            PlayerTableViewState? view = _latestView;
            if (pending == null || !pending.CommandVersion.HasValue || !pending.EventSeq.HasValue || view == null) return;
            if (!view.Identity.IsPrivateAuthorized || view.Own?.Control == null || view.Own.Control.ControlledByComputer ||
                view.Own.Control.ControlEpoch != pending.ControlEpoch || !SameBindingIdentity(pending.Identity, view.Identity) ||
                !string.Equals(pending.Identity.RoundId, view.Identity.RoundId, StringComparison.Ordinal))
            { _markMotionReceipt = null; return; }
            if (view.Identity.StateVersion < pending.CommandVersion.Value || view.Identity.EventSeq < pending.EventSeq.Value) return;
            _markMotionReceipt = null;
            if (view.Identity.StateVersion != pending.CommandVersion.Value || pending.Tiles.Count != MarkSize) return;
            var marks = view.Own.Cheat?.TileMark;
            if (marks == null) return;
            foreach (PlayerTileMarkGroupState group in marks.Groups)
            {
                if (pending.PreviousGroups.Contains(group.GroupId) || group.Tiles.Count != pending.Tiles.Count) continue;
                var ids = new HashSet<uint>();
                foreach (PlayerMarkedTileState tile in group.Tiles) ids.Add(tile.TileId);
                if (ids.SetEquals(pending.Tiles)) { _v3TableView?.BeginConfirmedMarkPulse(ids.ToArray()); return; }
            }
        }

        private void TryStartCheatFeeFlash()
        {
            CheatFeeReceipt? pending = _cheatFeeReceipt;
            PlayerTableViewState? view = _latestView;
            if (pending == null || !pending.CommandVersion.HasValue || !pending.EventSeq.HasValue || view == null) return;
            if (!view.Identity.IsPrivateAuthorized || view.Own?.Control == null || view.Own.Control.ControlledByComputer ||
                view.Own.Control.ControlEpoch != pending.ControlEpoch || !SameBindingIdentity(pending.Identity, view.Identity) ||
                !string.Equals(pending.Identity.RoundId, view.Identity.RoundId, StringComparison.Ordinal))
            { _cheatFeeReceipt = null; return; }
            if (view.Identity.StateVersion < pending.CommandVersion.Value || view.Identity.EventSeq < pending.EventSeq.Value) return;
            _cheatFeeReceipt = null;
            if (view.Identity.StateVersion != pending.CommandVersion.Value || view.Own.Cheat == null) return;
            PlayerCheatLedgerEntryState? entry = null;
            foreach (PlayerCheatLedgerEntryState item in view.Own.Cheat.Ledger)
            {
                if (pending.EntryIds.Contains(item.EntryId)) continue;
                if (entry != null || string.IsNullOrEmpty(item.EntryId)) return;
                entry = item;
            }
            if (entry == null || entry.Amount >= 0 || entry.BalanceAfter != view.Own.Cheat.CheatPoints) return;
            try { if (checked(pending.Balance + entry.Amount) != entry.BalanceAfter) return; }
            catch (OverflowException) { return; }
            if (!IsV3TableActive || AnimationsSuspended || _v3TableView?.MotionMode != V3MotionMode.Normal || _cheatPointsText == null) return;
            ClearCheatFeeFlash();
            _cheatFeePreviousColor = _cheatPointsText.color;
            _cheatPointsText.color = new Color(1f, .82f, .3f, 1f);
            _cheatFeeFlashUntil = Time.realtimeSinceStartup + .12f;
        }

        private void TryStartBeamMotion()
        {
            BeamMotionReceipt? pending = _beamMotionReceipt;
            PlayerTableViewState? view = _latestView;
            if (pending == null || !pending.CommandVersion.HasValue || !pending.EventSeq.HasValue || view == null) return;
            _beamMotionDiagnostic = 3;
            if (!view.Identity.IsPrivateAuthorized || view.Own?.Control == null || view.Own.Control.ControlledByComputer ||
                view.Own.Control.ControlEpoch != pending.ControlEpoch || !SameBindingIdentity(pending.Identity, view.Identity) ||
                !string.Equals(pending.Identity.RoundId, view.Identity.RoundId, StringComparison.Ordinal))
            { _beamMotionReceipt = null; _v3TableView?.CloseWall(); return; }
            if (view.Identity.StateVersion < pending.CommandVersion.Value || view.Identity.EventSeq < pending.EventSeq.Value) { _beamMotionDiagnostic = 4; return; }
            _beamMotionReceipt = null;
            bool started = false;
            _beamMotionDiagnostic = 5;
            try
            {
            if (_clientClock.MonotonicMilliseconds >= pending.Deadline || view.Identity.StateVersion != pending.CommandVersion.Value || view.Own.Cheat?.BeamSwap != null ||
                view.Own.DrawnTileId != pending.Drawn || view.Own.LocalWallPositions == null ||
                !IsV3TableActive || AnimationsSuspended || view.Paused || _v3TableView == null ||
                IsHandSortEnabled != pending.Sorted || _v3TableView.Graphic == null || _v3TableView.Graphic.rectTransform.rect != pending.ViewRect ||
                _v3TableView.CurrentState == null || _v3TableView.CurrentState.Skin.scales.Length == 0 || _v3TableView.CurrentState.Skin.offsets.Length == 0 ||
                _v3TableView.CurrentState.Skin.scales[0] != pending.HandScale ||
                _v3TableView.CurrentState.Skin.offsets[0] != pending.HandOffset) return;
            var wall = view.Own.LocalWallPositions;
            bool targetExists = pending.SlotKind == PlayerBeamSwapSlotKind.Wall
                ? pending.SlotIndex >= wall.Start && pending.SlotIndex < wall.EndExclusive && wall.OccupiedSlots.Contains(pending.SlotIndex)
                : pending.SlotKind == PlayerBeamSwapSlotKind.DeadWall
                    ? pending.SlotIndex < 14 && (pending.SlotIndex >= 4 || pending.SlotIndex >= wall.RinshanPointer) &&
                      !(pending.SlotIndex >= 4 && pending.SlotIndex % 2 == 0 && (pending.SlotIndex - 4) / 2 < view.Board.DoraIndicators.Count)
                    : pending.SlotKind == PlayerBeamSwapSlotKind.Replacement && pending.SlotIndex < wall.ReplacementCount && pending.SlotIndex < 4;
            if (!targetExists) return;
            _beamMotionDiagnostic = 6;
            var after = new List<uint>();
            PlayerTableV3Mapper.BuildDisplayedClosedTiles(view.Own, IsHandSortEnabled, after);
            var beforeSet = new HashSet<uint>(pending.Before);
            uint? incoming = null;
            foreach (uint tile in after)
                if (!beforeSet.Contains(tile)) { if (incoming.HasValue) return; incoming = tile; }
            if (!incoming.HasValue || (pending.VisibleIncoming.HasValue && pending.VisibleIncoming != incoming) ||
                !V3HandTransition.TryPairExchange(pending.Before, after, pending.Outgoing, incoming.Value,
                    out _, out int incomingSlot, out int[] sources)) return;
            _beamMotionDiagnostic = 7;
            int incomingFace = TileFaceMapper.ToV3FaceIndex(incoming.Value);
            int outgoingFace = TileFaceMapper.ToV3FaceIndex(pending.Outgoing);
            if (incomingFace < 0 || outgoingFace < 0) return;
            bool outgoingStillVisible = false;
            var renderedWall = _v3TableView.CurrentState?.WallSlots;
            if (renderedWall != null)
                foreach (V3WallSlot slot in renderedWall)
                    if (slot.Kind == (int)pending.SlotKind && slot.Index == (int)pending.SlotIndex && slot.Occupied &&
                        slot.Marked && slot.MarkedTileId == pending.Outgoing && slot.Face == outgoingFace)
                    { outgoingStillVisible = true; break; }
            started = _v3TableView.BeginConfirmedBeamSwap(incoming.Value, pending.Outgoing, pending.EventSeq.Value, incomingSlot,
                incomingFace, outgoingFace, pending.VisibleIncoming.HasValue, pending.WallPose, pending.HandPose, pending.Marked,
                after, sources, pending.BeforePoses, pending.BeforeMarked, pending.BeforeDisabled, outgoingStillVisible);
            _beamMotionDiagnostic = started ? 8 : 9;
            }
            finally
            {
                if (started) _v3TableView?.BeginWallDismiss((int)pending.SlotKind, (int)pending.SlotIndex);
                else _v3TableView?.CloseWall();
            }
        }

        private void TryStartSleeveMotion()
        {
            SleeveMotionReceipt? pending = _sleeveMotionReceipt;
            PlayerTableViewState? view = _latestView;
            if (pending == null || !pending.CommandVersion.HasValue || !pending.EventSeq.HasValue || view == null) return;
            _sleeveMotionDiagnostic = 3;
            if (!view.Identity.IsPrivateAuthorized || view.Own?.Control == null || view.Own.Control.ControlledByComputer ||
                view.Own.Control.ControlEpoch != pending.ControlEpoch || !SameBindingIdentity(pending.Identity, view.Identity) ||
                !string.Equals(pending.Identity.RoundId, view.Identity.RoundId, StringComparison.Ordinal))
            { _sleeveMotionReceipt = null; return; }
            if (view.Identity.StateVersion < pending.CommandVersion.Value || view.Identity.EventSeq < pending.EventSeq.Value) { _sleeveMotionDiagnostic = 4; return; }
            _sleeveMotionReceipt = null;
            if (_clientClock.MonotonicMilliseconds >= pending.Deadline || view.Identity.StateVersion != pending.CommandVersion.Value || view.Own.Cheat?.ImmediateSleeveBloom != null ||
                view.Own.DrawnTileId != pending.Selected || pending.PreviousDrawn == pending.Selected ||
                !IsV3TableActive || AnimationsSuspended || view.Paused || _v3TableView == null || _v3TableView.Graphic == null ||
                _v3TableView.Graphic.rectTransform.rect != pending.ViewRect || IsHandSortEnabled != pending.Sorted ||
                _v3TableView.CurrentState == null || _v3TableView.CurrentState.Skin.scales.Length == 0 || _v3TableView.CurrentState.Skin.offsets.Length == 0 ||
                _v3TableView.CurrentState.Skin.scales[0] != pending.HandScale ||
                _v3TableView.CurrentState.Skin.offsets[0] != pending.HandOffset) { _sleeveMotionDiagnostic = 5; return; }
            var closed = new List<uint>();
            PlayerTableV3Mapper.BuildDisplayedClosedTiles(view.Own, IsHandSortEnabled, closed);
            if (!pending.Closed.SequenceEqual(closed) || closed.Contains(pending.Selected)) { _sleeveMotionDiagnostic = 6; return; }
            int face = TileFaceMapper.ToV3FaceIndex(pending.Selected);
            if (face < 0) return;
            _sleeveMotionDiagnostic = _v3TableView.BeginConfirmedSleeveDelivery(pending.Selected, pending.EventSeq.Value, face,
                pending.Source, pending.DrawKind == PlayerSleeveBloomDrawKind.Rinshan) ? 8 : 7;
        }

        private void ClearCheatFeeFlash()
        {
            if (_cheatFeeFlashUntil > 0f && _cheatPointsText != null) _cheatPointsText.color = _cheatFeePreviousColor;
            _cheatFeeFlashUntil = 0f;
        }

        private long VisualOfferDeadline(bool hasDeadline, PlayerCountdown? countdown)
        {
            if (!hasDeadline) return long.MaxValue;
            long now = _clientClock.MonotonicMilliseconds;
            if (countdown == null) return now;
            long remaining = countdown.RemainingMilliseconds(now);
            return remaining >= long.MaxValue - now ? long.MaxValue : now + remaining;
        }

        public void OpenSleeveBloomDialog()
        {
            if (!ConsumeInputLifecycle(_sleeveBloomButton?.gameObject)) return;
            var cheat = _latestView?.Own?.Cheat;
            if (cheat == null) return;

            var sleeve = cheat.ImmediateSleeveBloom ?? cheat.OffTurnSleeveBloom;
            if (cheat.LifecycleMode == PlayerCheatLifecycleMode.RuntimeArming && sleeve == null)
            {
                if (cheat.BeamSwap != null)
                {
                    UpdateStatusText("请先完成当前移花接木选择");
                    return;
                }

                PlayerArmedDrawCheatKind next = cheat.ArmedCheatKind == PlayerArmedDrawCheatKind.SleeveBloom
                    ? PlayerArmedDrawCheatKind.None
                    : PlayerArmedDrawCheatKind.SleeveBloom;
                SubmitArmDrawCheat(next);
                return;
            }

            if (LocalLiteRunContext.Enabled && sleeve == null && _latestView != null &&
                CanPreselectSleeve(_latestView) && !HasOffTurnSleeveDecision(_latestView))
            {
                _sleeveBeforeDraw = !_sleeveBeforeDraw;
                RenderCheats(_latestView);
                return;
            }

            if (sleeve == null)
            {
                var ownerContext = BuildOwnerContext();
                if (ownerContext == null) return;

                bool ownTurn = _latestView != null &&
                    _latestView.Board.CurrentSeat == _latestView.Identity.Seat &&
                    _latestView.Board.Phase == PlayerGamePhase.CheatWindow &&
                    _latestView.Own?.DrawnTileId != null;
                bool isOffTurn = !ownTurn && !string.IsNullOrEmpty(cheat.WindowId);
                var kind = isOffTurn ? TableIntentKind.SubmitSleeveBloomOffTurn : TableIntentKind.SubmitSleeveBloom;
                var outcome = _interactionState.BuildIntent(kind, ownerContext);
                if (outcome.Accepted && outcome.Intent != null)
                {
                    SubmitIntentAsync(outcome.Intent);
                }
                else
                {
                    UpdateStatusText($"袖里藏花无法发动: {FormatRejection(outcome.Code)}");
                }
                return;
            }

            if (sleeve.HasDeadline && (sleeve.Countdown == null || sleeve.Countdown.IsExpired(_clientClock.MonotonicMilliseconds)))
            {
                UpdateStatusText("袖里藏花已过期");
                CloseSleeveBloomDialog();
                return;
            }

            _currentSleeveOfferId = sleeve.OfferId;
            if (_submittedSleeveOfferId != null && !MatchesSubmittedSleeveContext(sleeve))
            {
                ClearSubmittedSleeveLatch();
            }
            if (_sleeveBloomDialog != null) _sleeveBloomDialog.SetActive(true);

            ApplySleeveBloomChoicePresentation(sleeve);
            if (_sleeveBloomStatusText != null)
            {
                _sleeveBloomStatusText.text = FormatSleeveStatusHeader(sleeve);
            }
            if (IsV3TableActive)
            {
                ConfigureV3SleeveBloomDialogChrome(active: true);
                UpdateV3SleevePreviewCards(sleeve);
            }
        }

        public void CloseSleeveBloomDialog()
        {
            _sleeveRevealStart = -1f;
            if (_sleeveBloomDialog != null) _sleeveBloomDialog.SetActive(false);
            for (int i = 0; i < _v3SleevePreviewButtons.Length; i++)
            {
                if (_v3SleevePreviewButtons[i] != null)
                {
                    _v3SleevePreviewButtons[i]!.interactable = false;
                    _v3SleevePreviewButtons[i]!.transform.localScale = Vector3.one;
                }
                if (_v3SleevePreviewFaces[i] != null) { _v3SleevePreviewFaces[i]!.sprite = null; _v3SleevePreviewFaces[i]!.enabled = false; }
                if (_v3SleevePreviewBadges[i] != null) _v3SleevePreviewBadges[i]!.text = string.Empty;
            }
            _currentSleeveOfferId = null;
        }

        public void OnSleeveKeepOriginalClicked()
        {
            var cheat = _latestView?.Own?.Cheat;
            var sleeve = cheat?.ImmediateSleeveBloom ?? cheat?.OffTurnSleeveBloom;
            if (sleeve == null || sleeve.IsOffTurn)
            {
                CloseSleeveBloomDialog();
                return;
            }

            OnSleeveChoiceClicked(SleeveBloomChoice.First, _sleevePassButton?.gameObject);
        }

        public void OnSleeveChoiceClicked(string choice)
        {
            var enumChoice = string.Equals(choice, "THIRD", StringComparison.OrdinalIgnoreCase)
                ? SleeveBloomChoice.Third
                : string.Equals(choice, "SWAP", StringComparison.OrdinalIgnoreCase) ||
                             string.Equals(choice, "SECOND", StringComparison.OrdinalIgnoreCase)
                ? SleeveBloomChoice.Second
                : SleeveBloomChoice.First;
            OnSleeveChoiceClicked(enumChoice);
        }

        public void OnSleeveChoiceClicked(SleeveBloomChoice choice)
        {
            OnSleeveChoiceClicked(choice, sourceButtonOverride: null);
        }

        private void OnSleeveCardClicked(SleeveBloomChoice choice)
        {
            int idx = choice switch
            {
                SleeveBloomChoice.First => 0,
                SleeveBloomChoice.Second => 1,
                SleeveBloomChoice.Third => 2,
                _ => -1
            };
            GameObject? cardGo = idx >= 0 && idx < _v3SleevePreviewButtons.Length
                ? _v3SleevePreviewButtons[idx]?.gameObject
                : null;
            OnSleeveChoiceClicked(choice, cardGo);
        }

        private void OnSleeveChoiceClicked(SleeveBloomChoice choice, GameObject? sourceButtonOverride)
        {
            GameObject? btnTarget = sourceButtonOverride ?? (choice switch
            {
                SleeveBloomChoice.First => _sleeveStoreButton?.gameObject,
                SleeveBloomChoice.Second => _sleeveSwapButton?.gameObject,
                SleeveBloomChoice.Third => _sleeveThirdButton?.gameObject,
                _ => null
            });
            if (!ConsumeInputLifecycle(btnTarget)) return;
            var cheat = _latestView?.Own?.Cheat;
            var sleeve = cheat?.ImmediateSleeveBloom ?? cheat?.OffTurnSleeveBloom;
            if (sleeve == null) return;
            if (_sleeveBloomDialog == null || !_sleeveBloomDialog.activeInHierarchy) return;
            if (!CanOperateSleeveOffer(sleeve))
            {
                return;
            }

            if (sleeve.HasDeadline && (sleeve.Countdown == null || sleeve.Countdown.IsExpired(_clientClock.MonotonicMilliseconds)))
            {
                UpdateStatusText("袖里藏花已过期");
                CloseSleeveBloomDialog();
                return;
            }

            var ownerContext = BuildOwnerContext();
            if (ownerContext == null) return;

            bool offTurn = cheat?.OffTurnSleeveBloom != null;
            var selectOutcome = _interactionState.SelectSleeveBloom(offTurn, choice);
            if (!selectOutcome.Accepted)
            {
                UpdateStatusText($"袖里藏花选择失败: {FormatRejection(selectOutcome.Code)}");
                return;
            }

            var outcome = _interactionState.BuildIntent(
                offTurn ? TableIntentKind.SubmitSleeveBloomOffTurnChoice : TableIntentKind.SubmitSleeveBloomChoice,
                ownerContext);

            if (outcome.Accepted && outcome.Intent != null)
            {
                RecordSubmittedSleeveContext(outcome.Intent.Command.RequestId.Value, sleeve);
                _sleeveMotionReceipt = null;
                _sleeveMotionDiagnostic = 0;
                int selectedIndex = choice == SleeveBloomChoice.First ? 0 : choice == SleeveBloomChoice.Second ? 1 :
                    choice == SleeveBloomChoice.Third ? 2 : -1;
                uint? selected = selectedIndex == 0 ? sleeve.FirstTileId : selectedIndex == 1 ? sleeve.SecondTileId :
                    selectedIndex == 2 ? sleeve.ThirdTileId : null;
                if (!offTurn && IsV3TableActive && _latestView?.Own?.Control != null && !_latestView.Own.Control.ControlledByComputer &&
                    _v3TableView != null && selected.HasValue && selectedIndex >= 0 &&
                    (sleeve.DrawKind == PlayerSleeveBloomDrawKind.Normal || sleeve.DrawKind == PlayerSleeveBloomDrawKind.Rinshan) &&
                    _v3SleevePreviewButtons[selectedIndex] != null && _v3TableView.Graphic != null && _v3TableView.CurrentState != null &&
                    _v3TableView.CurrentState.Skin.scales.Length > 0 && _v3TableView.CurrentState.Skin.offsets.Length > 0 &&
                    _v3TableView.TryCapturePrivateCard((RectTransform)_v3SleevePreviewButtons[selectedIndex]!.transform, out V3MotionPose source))
                {
                    var closed = new List<uint>();
                    PlayerTableV3Mapper.BuildDisplayedClosedTiles(_latestView.Own, IsHandSortEnabled, closed);
                    _sleeveMotionReceipt = new SleeveMotionReceipt { Request = outcome.Intent.Command.RequestId.Value,
                        Identity = _latestView.Identity, ControlEpoch = _latestView.Own.Control.ControlEpoch,
                        OfferId = sleeve.OfferId, Turn = sleeve.CreatedTurnNumber, DrawKind = sleeve.DrawKind,
                        Selected = selected.Value, PreviousDrawn = _latestView.Own.DrawnTileId, Closed = closed.ToArray(), Source = source,
                        ViewRect = _v3TableView.Graphic.rectTransform.rect, Sorted = IsHandSortEnabled,
                        HandScale = _v3TableView.CurrentState.Skin.scales[0], HandOffset = _v3TableView.CurrentState.Skin.offsets[0],
                        Deadline = VisualOfferDeadline(sleeve.HasDeadline, sleeve.Countdown) };
                    _sleeveMotionDiagnostic = 1;
                }
                SubmitIntentAsync(outcome.Intent);
                CloseSleeveBloomDialog();
            }
            else
            {
                UpdateStatusText($"袖里藏花无法提交: {FormatRejection(outcome.Code)}");
            }
        }

        private void RecordSubmittedSleeveContext(string requestId, PlayerSleeveBloomState sleeve)
        {
            _submittedSleeveRequestId = requestId;
            _submittedSleeveOfferId = sleeve.OfferId;
            _submittedSleeveRoundId = _latestView?.Identity.RoundId;
            _submittedSleeveGeneration = _latestView?.Identity.Generation ?? 0;
            _submittedSleeveScopeId = _latestView?.Identity.ScopeId;
            _submittedSleeveWindowId = sleeve.WindowId;
            _submittedSleeveCreatedTurnNumber = sleeve.CreatedTurnNumber;
        }

        private void ClearSubmittedSleeveLatch()
        {
            _submittedSleeveRequestId = null;
            _submittedSleeveOfferId = null;
            _submittedSleeveRoundId = null;
            _submittedSleeveGeneration = 0;
            _submittedSleeveScopeId = null;
            _submittedSleeveWindowId = null;
            _submittedSleeveCreatedTurnNumber = 0;
        }

        private void ClearSubmittedSleeveLatchIfRequest(string? requestId)
        {
            if (!string.IsNullOrEmpty(requestId) &&
                string.Equals(_submittedSleeveRequestId, requestId, StringComparison.Ordinal))
            {
                ClearSubmittedSleeveLatch();
            }
        }

        private bool MatchesSubmittedSleeveContext(PlayerSleeveBloomState? sleeve)
        {
            if (sleeve == null ||
                _latestView == null ||
                string.IsNullOrEmpty(_submittedSleeveRequestId) ||
                string.IsNullOrEmpty(_submittedSleeveOfferId))
            {
                return false;
            }

            return string.Equals(_submittedSleeveOfferId, sleeve.OfferId, StringComparison.Ordinal) &&
                   string.Equals(_submittedSleeveRoundId, _latestView.Identity.RoundId, StringComparison.Ordinal) &&
                   _submittedSleeveGeneration == _latestView.Identity.Generation &&
                   string.Equals(_submittedSleeveScopeId, _latestView.Identity.ScopeId, StringComparison.Ordinal) &&
                   string.Equals(_submittedSleeveWindowId, sleeve.WindowId, StringComparison.Ordinal) &&
                   _submittedSleeveCreatedTurnNumber == sleeve.CreatedTurnNumber;
        }

        private void UpdateSleeveBloomDialog(PlayerSleeveBloomState? sleeve)
        {
            if (sleeve == null)
            {
                ClearSubmittedSleeveLatch();
                CloseSleeveBloomDialog();
                return;
            }

            if (_submittedSleeveOfferId != null && !MatchesSubmittedSleeveContext(sleeve))
            {
                ClearSubmittedSleeveLatch();
            }

            if (_sleeveBloomDialog != null && _sleeveBloomDialog.activeSelf)
            {
                ApplySleeveBloomChoicePresentation(sleeve);
                if (_sleeveBloomStatusText != null)
                {
                    _sleeveBloomStatusText.text = FormatSleeveStatusHeader(sleeve);
                }
                if (IsV3TableActive)
                {
                    ConfigureV3SleeveBloomDialogChrome(active: true);
                    UpdateV3SleevePreviewCards(sleeve);
                }
            }
        }

        private void ApplySleeveBloomChoicePresentation(PlayerSleeveBloomState sleeve)
        {
            bool canOperate = CanOperateSleeveOffer(sleeve);
            string firstLabel = FormatSleeveSourceLabel(sleeve, 0);
            string secondLabel = FormatSleeveSourceLabel(sleeve, 1);
            string thirdLabel = FormatSleeveSourceLabel(sleeve, 2);
            if (_sleeveTileDisplayText != null)
            {
                string first = FormatSleeveOptionText(sleeve.FirstTileId, sleeve.FirstCanTsumo, sleeve.FirstCanClosedKan);
                string second = FormatSleeveOptionText(sleeve.SecondTileId, sleeve.SecondCanTsumo, sleeve.SecondCanClosedKan);
                string third = sleeve.ThirdTileId.HasValue
                    ? $" | {thirdLabel}: " + FormatSleeveOptionText(sleeve.ThirdTileId, sleeve.ThirdCanTsumo, sleeve.ThirdCanClosedKan)
                    : string.Empty;
                _sleeveTileDisplayText.text = $"{firstLabel}: {first} | {secondLabel}: {second}{third}";
            }

            SetSleeveChoiceButtonLabel(_sleeveStoreButton, sleeve.FirstTileId, firstLabel, sleeve.FirstCanTsumo, sleeve.FirstCanClosedKan);
            SetSleeveChoiceButtonLabel(_sleeveSwapButton, sleeve.SecondTileId, secondLabel, sleeve.SecondCanTsumo, sleeve.SecondCanClosedKan);
            if (_sleeveStoreButton != null) _sleeveStoreButton.interactable = canOperate && sleeve.FirstTileId.HasValue;
            if (_sleeveSwapButton != null) _sleeveSwapButton.interactable = canOperate && sleeve.SecondTileId.HasValue;
            if (_sleeveThirdButton != null)
            {
                bool showThird = sleeve.ThirdTileId.HasValue;
                _sleeveThirdButton.gameObject.SetActive(showThird);
                _sleeveThirdButton.interactable = canOperate && showThird;
                SetSleeveChoiceButtonLabel(_sleeveThirdButton, sleeve.ThirdTileId, thirdLabel, sleeve.ThirdCanTsumo, sleeve.ThirdCanClosedKan);
            }
            if (_sleevePassButton != null)
            {
                bool showKeepOriginal = !sleeve.IsOffTurn;
                _sleevePassButton.gameObject.SetActive(showKeepOriginal);
                _sleevePassButton.interactable = canOperate && showKeepOriginal && sleeve.FirstTileId.HasValue;
                SetActionLabel(_sleevePassButton, "保持原摸牌");
            }
        }

        private bool CanOperateSleeveOffer(PlayerSleeveBloomState sleeve)
        {
            if (_latestView == null || !_latestView.Identity.IsPrivateAuthorized || _latestView.Own == null)
            {
                return false;
            }
            if (_interactionState.Pending != null || MatchesSubmittedSleeveContext(sleeve))
            {
                return false;
            }
            if (_latestView.Own.Control?.ControlledByComputer == true)
            {
                return false;
            }
            if (sleeve.HasDeadline && (sleeve.Countdown == null || sleeve.Countdown.IsExpired(_clientClock.MonotonicMilliseconds)))
            {
                return false;
            }
            if (!sleeve.IsOffTurn && _latestView.Own.Decision != null &&
                _latestView.Own.Decision.Countdown.IsExpired(_clientClock.MonotonicMilliseconds))
            {
                return false;
            }
            return true;
        }

        private string FormatSleeveSourceLabel(PlayerSleeveBloomState sleeve, int index)
        {
            uint? tileId = index switch
            {
                0 => sleeve.FirstTileId,
                1 => sleeve.SecondTileId,
                _ => sleeve.ThirdTileId
            };
            bool fromOwnSleeve = tileId.HasValue && IsTileInOwnSleeve(tileId.Value);
            if (sleeve.IsOffTurn)
            {
                return fromOwnSleeve
                    ? $"袖牌候选{index + 1}"
                    : index switch
                    {
                        0 => "山牌候选1",
                        1 => "山牌候选2",
                        _ => "山牌候选3"
                    };
            }

            if (index == 0)
            {
                return sleeve.DrawKind == PlayerSleeveBloomDrawKind.Rinshan ? "原岭上" : "原摸牌";
            }

            if (fromOwnSleeve)
            {
                return index == 1 ? "袖牌换入" : "袖牌候选3";
            }

            return index == 1
                ? (sleeve.DrawKind == PlayerSleeveBloomDrawKind.Rinshan ? "岭上换牌" : "山牌换入")
                : "山牌候选3";
        }

        private bool IsTileInOwnSleeve(uint tileId)
        {
            var sleeveTiles = _latestView?.Own?.SleeveTiles;
            if (sleeveTiles == null) return false;
            for (int i = 0; i < sleeveTiles.Count; i++)
            {
                if (sleeveTiles[i] == tileId) return true;
            }
            return false;
        }

        private void EnsureSleeveThirdButton()
        {
            if (_sleeveBloomDialog != null)
            {
                RectTransform? dialogRect = _sleeveBloomDialog.GetComponent<RectTransform>();
                if (dialogRect != null && dialogRect.sizeDelta.y < 240f)
                {
                    dialogRect.sizeDelta = new Vector2(dialogRect.sizeDelta.x, 240f);
                }
            }
            if (_sleeveThirdButton != null || _sleeveSwapButton == null) return;
            _sleeveThirdButton = Instantiate(_sleeveSwapButton, _sleeveSwapButton.transform.parent);
            _sleeveThirdButton.name = "SleeveBloomCandidate3";
            _sleeveThirdButton.onClick.RemoveAllListeners();
            _sleeveThirdButton.onClick.AddListener(() => OnSleeveChoiceClicked(SleeveBloomChoice.Third));
            RectTransform rect = _sleeveThirdButton.GetComponent<RectTransform>();
            RectTransform source = _sleeveSwapButton.GetComponent<RectTransform>();
            if (rect != null && source != null) rect.anchoredPosition = source.anchoredPosition + new Vector2(0f, -46f);
            _sleeveThirdButton.gameObject.SetActive(false);
        }

        private static string FormatSleeveOptionText(uint? tileId, bool canTsumo, bool canClosedKan)
        {
            if (!tileId.HasValue) return "无";
            string text = TileTextHelper.FormatTile(tileId.Value);
            if (canTsumo) text += "[自摸]";
            if (canClosedKan) text += "[暗杠]";
            return text;
        }

        private static void SetSleeveChoiceButtonLabel(
            Button? button,
            uint? tileId,
            string prefix,
            bool canTsumo = false,
            bool canClosedKan = false)
        {
            if (button == null || !tileId.HasValue) return;
            TextMeshProUGUI? label = button.GetComponentInChildren<TextMeshProUGUI>();
            if (label != null) label.text = prefix + ": " + FormatSleeveOptionText(tileId, canTsumo, canClosedKan);
        }

        private void SubmitArmDrawCheat(PlayerArmedDrawCheatKind kind)
        {
            var ownerContext = BuildOwnerContext();
            if (ownerContext == null) return;

            var selectOutcome = _interactionState.SelectArmDrawCheat(kind);
            if (!selectOutcome.Accepted)
            {
                UpdateStatusText($"千术开启操作失败: {FormatRejection(selectOutcome.Code)}");
                return;
            }

            var outcome = _interactionState.BuildIntent(TableIntentKind.ArmDrawCheat, ownerContext);
            if (outcome.Accepted && outcome.Intent != null)
            {
                SubmitIntentAsync(outcome.Intent);
            }
            else
            {
                UpdateStatusText($"千术开启无法提交: {FormatRejection(outcome.Code)}");
            }
        }

        public void OpenBeamSwapDialog()
        {
            OpenBeamSwapDialogCore(_beamSwapButton?.gameObject);
        }

        private void OpenBeamSwapDialogCore(GameObject? inputSource)
        {
            if (!ConsumeInputLifecycle(inputSource)) return;
            var cheat = _latestView?.Own?.Cheat;
            if (cheat == null) return;

            if (cheat.LifecycleMode == PlayerCheatLifecycleMode.RuntimeArming && cheat.BeamSwap == null)
            {
                if (cheat.ImmediateSleeveBloom != null || cheat.OffTurnSleeveBloom != null)
                {
                    UpdateStatusText("请先完成当前袖里藏花选择");
                    return;
                }

                PlayerArmedDrawCheatKind next = cheat.ArmedCheatKind == PlayerArmedDrawCheatKind.BeamSwap
                    ? PlayerArmedDrawCheatKind.None
                    : PlayerArmedDrawCheatKind.BeamSwap;
                SubmitArmDrawCheat(next);
                return;
            }

            if (cheat.BeamSwap == null)
            {
                var ownerContext = BuildOwnerContext();
                if (ownerContext == null) return;

                var outcome = _interactionState.BuildIntent(TableIntentKind.SubmitBeamSwap, ownerContext);
                if (outcome.Accepted && outcome.Intent != null)
                {
                    SubmitIntentAsync(outcome.Intent);
                }
                else
                {
                    UpdateStatusText($"移花接木无法发动: {FormatRejection(outcome.Code)}");
                }
                return;
            }

            var beam = cheat.BeamSwap;
            if (beam.HasDeadline && (beam.Countdown == null || beam.Countdown.IsExpired(_clientClock.MonotonicMilliseconds)))
            {
                UpdateStatusText("移花接木已过期");
                CloseBeamSwapDialog();
                return;
            }

            _currentBeamOfferId = beam.OfferId;
            if (IsV3TableActive)
            {
                if (!CanUseV3Beam(_latestView, beam.OfferId)) return;
                _v3BeamActive = true;
                _v3BeamBindingKey = BeamSwapPresentationPolicy.BindingKey(_latestView!);
                if (_beamSwapDialog != null) _beamSwapDialog.SetActive(false);
                SyncV3TableState(_latestView!);
                PlayerBeamSwapCandidateState? pageTarget = _selectedBeamCandidate ??
                    (beam.Candidates.Count > 0 ? beam.Candidates[0] : null);
                bool positioned = _v3TableView?.OpenWallAt(pageTarget != null ? (int)pageTarget.SlotKind : 0,
                    pageTarget != null ? (int)pageTarget.SlotIndex : 0) == true;
                if (positioned) _v3OpenedBeamOfferId = beam.OfferId;
                UpdateBeamSwapStatus();
                return;
            }
            _selectedBeamHandTile = null;
            _selectedBeamCandidate = null;
            if (_beamSwapDialog != null) _beamSwapDialog.SetActive(true);
            UpdateBeamSwapDialog(beam);
            if (_latestView != null) RenderOwnHand(_latestView);
        }

        public void CloseBeamSwapDialog()
        {
            bool wasV3BeamActive = _v3BeamActive;
            if (_beamSwapDialog != null) _beamSwapDialog.SetActive(false);
            _v3BeamActive = false;
            _v3TableView?.SetWallOfferStatus(false, string.Empty, false, false);
            if (wasV3BeamActive) _v3TableView?.CloseWall();
            _currentBeamOfferId = null;
            _selectedBeamHandTile = null;
            _selectedBeamCandidate = null;
            if (_latestView != null) RenderOwnHand(_latestView);
        }

        private void UpdateBeamSwapDialog(PlayerBeamSwapState? beam)
        {
            if (beam == null)
            {
                CloseBeamSwapDialog();
                return;
            }

            if (IsV3TableActive)
            {
                if (_beamSwapDialog != null) _beamSwapDialog.SetActive(false);
                UpdateBeamSwapStatus();
                return;
            }

            if (_beamSlotButtons != null && _beamSlotButtons.Length > 0 && beam.Candidates.Count > _beamSlotButtons.Length)
            {
                var parent = _beamSlotButtons[0].transform.parent;
                var newButtons = new List<Button>(_beamSlotButtons);
                var newTexts = new List<TextMeshProUGUI>(_beamSlotTexts);
                for (int i = _beamSlotButtons.Length; i < beam.Candidates.Count; i++)
                {
                    var template = _beamSlotButtons[0].gameObject;
                    var clone = UnityEngine.Object.Instantiate(template, parent);
                    clone.name = $"BeamSlot_{i}";
                    var btn = clone.GetComponent<Button>();
                    var txt = clone.GetComponentInChildren<TextMeshProUGUI>();
                    int slotIndex = i;
                    btn.onClick.RemoveAllListeners();
                    btn.onClick.AddListener(() => OnBeamSlotClicked(slotIndex));
                    newButtons.Add(btn);
                    newTexts.Add(txt);
                }
                _beamSlotButtons = newButtons.ToArray();
                _beamSlotTexts = newTexts.ToArray();
            }

            for (int i = 0; i < _beamSlotButtons.Length; i++)
            {
                var btn = _beamSlotButtons[i];
                var txt = i < _beamSlotTexts.Length ? _beamSlotTexts[i] : null;

                if (i < beam.Candidates.Count)
                {
                    if (btn != null)
                    {
                        btn.gameObject.SetActive(true);
                        var rt = btn.GetComponent<RectTransform>();
                        if (rt != null)
                        {
                            int col = i % 4;
                            int row = i / 4;
                            float bx = -210f + (col * 140f);
                            float by = 35f - (row * 38f);
                            rt.anchoredPosition = new Vector2(bx, by);
                            rt.sizeDelta = new Vector2(135f, 34f);
                        }
                    }
                    if (txt != null)
                    {
                        var cand = beam.Candidates[i];
                        string tileStr = cand.TileId.HasValue ? TileTextHelper.FormatTile(cand.TileId.Value) : "未知";
                        string kindStr = TileTextHelper.FormatBeamSwapSlotKind(cand.SlotKind, cand.SlotIndex);
                        txt.text = $"{kindStr}: [{tileStr}]";
                    }
                }
                else
                {
                    if (btn != null) btn.gameObject.SetActive(false);
                    if (txt != null) txt.text = string.Empty;
                }
            }

            UpdateBeamSwapStatus();
        }

        public void OnBeamSlotClicked(int index)
        {
            var btn = (_beamSlotButtons != null && index < _beamSlotButtons.Length) ? _beamSlotButtons[index]?.gameObject : null;
            if (!ConsumeInputLifecycle(btn)) return;
            if (_latestView?.Own?.Cheat?.BeamSwap == null) return;

            var candidates = _latestView.Own.Cheat.BeamSwap.Candidates;
            if (index < candidates.Count)
            {
                var next = candidates[index];
                _selectedBeamCandidate = BeamSwapPresentationPolicy.SameCandidate(_selectedBeamCandidate, next) ? null : next;
                UpdateBeamSwapStatus();
            }
        }

        private void OnV3WallTileDropped(int slot, uint tileId, V3WallSlot target)
        {
            bool samePress = _armedV3BeamSwapOpen && _armedV3SlotIndex == slot && _armedV3SlotTileId == tileId;
            ClearArmedV3Slot();
            ResetLiteDoubleClick();
            if (!samePress || !_v3BeamActive || _v3TableView?.IsWallInteractive != true ||
                !CanUseV3Beam(_latestView, _currentBeamOfferId) || _latestView?.Own?.LocalWallPositions == null ||
                !TryResolveV3SlotTileId(slot, out uint currentId) || currentId != tileId) return;

            var own = _latestView.Own;
            var beam = own.Cheat!.BeamSwap!;
            if (own.DrawnTileId == tileId || beam.DrawnTileId == tileId || !beam.SelectableHandTileIds.Contains(tileId)) return;
            foreach (var candidate in beam.Candidates)
            {
                if ((int)candidate.SlotKind != target.Kind || candidate.SlotIndex != (uint)target.Index ||
                    candidate.CandidateId != target.CandidateId || candidate.TileId != target.CandidateTileId ||
                    !PlayerTableV3Mapper.IsBeamCandidateSelectable(own, _latestView.Board, candidate)) continue;
                _selectedBeamHandTile = tileId;
                _selectedBeamCandidate = candidate;
                ConfirmBeamSwap(null);
                return;
            }
        }

        private void OnV3WallSlotClicked(int kind, int index, string candidateId)
        {
            if (!_v3BeamActive || !CanUseV3Beam(_latestView, _currentBeamOfferId) || !ConsumeInputLifecycle(null)) return;
            var offer = _latestView!.Own!.Cheat!.BeamSwap!;
            foreach (var candidate in offer.Candidates)
            {
                if ((int)candidate.SlotKind != kind || candidate.SlotIndex != (uint)index ||
                    !string.Equals(candidate.CandidateId, candidateId, StringComparison.Ordinal) ||
                    !PlayerTableV3Mapper.IsBeamCandidateSelectable(_latestView.Own, _latestView.Board, candidate)) continue;
                _selectedBeamCandidate = BeamSwapPresentationPolicy.SameCandidate(_selectedBeamCandidate, candidate) ? null : candidate;
                SyncV3TableState(_latestView);
                UpdateBeamSwapStatus();
                return;
            }
        }

        private void TryToggleV3Wall()
        {
            var modal = UnityEngine.Object.FindFirstObjectByType<ModalPresenter>();
            if (!IsV3TableActive || _v3TableView == null || AnimationsSuspended ||
                _latestView == null || !_latestView.Identity.IsPrivateAuthorized || HasPendingControl() ||
                (modal != null && modal.IsOpen) ||
                !UiInputLifecycle.Instance.AcceptingInput || UiInputLifecycle.Instance.IsPaused ||
                (_candidateSelectionPanel != null && _candidateSelectionPanel.activeInHierarchy) ||
                (_tileMarkDialog != null && _tileMarkDialog.activeInHierarchy) ||
                (_sleeveBloomDialog != null && _sleeveBloomDialog.activeInHierarchy) ||
                (_preparationDialog != null && _preparationDialog.activeInHierarchy)) return;
            _v3TableView.ToggleWall();
        }

        private void OnV3WallConfirmRequested() => ConfirmBeamSwap(_v3TableView?.transform.Find("V3WallPanel/WallConfirm")?.gameObject);
        private void OnV3WallKeepRequested() => KeepBeamOriginal(_v3TableView?.transform.Find("V3WallPanel/WallKeep")?.gameObject);

        private void OnV3WallClearSelectionRequested()
        {
            if (!IsV3TableActive || !_v3BeamActive || _v3TableView?.IsWallInteractive != true || _latestView == null) return;
            if (!CanUseV3Beam(_latestView, _currentBeamOfferId)) return;
            if (!_selectedBeamHandTile.HasValue && _selectedBeamCandidate == null) return;
            _selectedBeamHandTile = null;
            _selectedBeamCandidate = null;
            SyncV3TableState(_latestView);
            UpdateBeamSwapStatus();
            RenderOwnHand(_latestView);
        }

        private void OnV3WallModeRequested()
        {
            if (!IsV3TableActive || _v3BeamActive || _v3TableView?.IsWallInteractive != true || _latestView == null) return;
            ComputeWallModeAction(_latestView, false, out bool canAct, out _);
            if (!canAct) return;
            GameObject? modeGo = _v3TableView.transform.Find("V3WallPanel/WallModeButton")?.gameObject;
            OpenBeamSwapDialogCore(modeGo);
        }

        private void ComputeWallModeAction(PlayerTableViewState view, bool beamVisible, out bool canAct, out string label)
        {
            canAct = false;
            label = "暂不可换";
            if (beamVisible)
            {
                label = "换牌选择";
                return;
            }
            var own = view.Own;
            var cheat = own?.Cheat;
            bool human = view.Identity.IsPrivateAuthorized && own?.Control != null && !own.Control.ControlledByComputer &&
                         !HasPendingControl() && !view.Paused && !AnimationsSuspended;
            if (!human || cheat == null ||
                view.Board.Phase == PlayerGamePhase.RoundEnd || view.Board.Phase == PlayerGamePhase.MatchEnd)
                return;
            if (cheat.BeamSwap != null && CanUseV3Beam(view))
            {
                canAct = true;
                label = "选择替换牌";
                return;
            }
            if (cheat.ImmediateSleeveBloom != null || cheat.OffTurnSleeveBloom != null || cheat.BeamSwap != null)
                return;
            bool riichi = view.Seat(view.Identity.Seat)?.Riichi == true;
            if (riichi) return;
            if (cheat.LifecycleMode == PlayerCheatLifecycleMode.RuntimeArming)
            {
                if (cheat.ArmedCheatKind == PlayerArmedDrawCheatKind.BeamSwap)
                {
                    canAct = true;
                    label = "已开启";
                    return;
                }
                if (cheat.CheatPoints >= 10)
                {
                    canAct = true;
                    label = "移花接木";
                }
                return;
            }
            bool hasDecision = own!.Decision != null && !own.Decision.Countdown.IsExpired(_clientClock.MonotonicMilliseconds);
            bool ownTurn = view.Board.CurrentSeat == view.Identity.Seat;
            if (hasDecision && ownTurn && own.DrawnTileId.HasValue &&
                view.Board.Phase == PlayerGamePhase.CheatWindow && HasDiscardOrMeld(view) && cheat.CheatPoints >= 10)
            {
                canAct = true;
                label = "移花接木";
            }
        }

        private void OnV3WallVisibilityChanged(bool open)
        {
            if (!open) _beamMotionReceipt = null;
            if (open == _wallTextSuppressed) return;
            _wallTextSuppressed = open;
            if (open)
            {
                if (_statusBannerText != null) _wallStatusWasEnabled = _statusBannerText.enabled;
                if (_animationBannerText != null) _wallAnimationWasEnabled = _animationBannerText.enabled;
                if (_lastDiscardText != null) _wallDiscardWasEnabled = _lastDiscardText.enabled;
                if (_doraIndicatorsText != null) _wallDoraWasEnabled = _doraIndicatorsText.enabled;
                if (_sessionInfoText != null) _wallSessionWasEnabled = _sessionInfoText.enabled;
                if (_controlStatusText != null) _wallControlTextWasEnabled = _controlStatusText.enabled;
                if (_uiModeToggleButton != null) _wallUiToggleWasActive = _uiModeToggleButton.gameObject.activeSelf;
                if (_backButton != null) _wallBackWasActive = _backButton.gameObject.activeSelf;
                if (_releaseControlButton != null) _wallReleaseWasActive = _releaseControlButton.gameObject.activeSelf;
                if (_claimControlButton != null) _wallClaimWasActive = _claimControlButton.gameObject.activeSelf;
                if (_turnCountdownText != null && IsV3TableActive)
                {
                    _wallCountdownSavedPos = _turnCountdownText.rectTransform.anchoredPosition;
                    _wallCountdownSavedSize = _turnCountdownText.rectTransform.sizeDelta;
                    _wallCountdownMoved = true;
                    SetRect(_turnCountdownText.rectTransform, new Vector2(515f, -120f), new Vector2(210f, 28f));
                }
                ApplyWallOverlaySuppression();
            }
            else
            {
                if (_statusBannerText != null) _statusBannerText.enabled = _wallStatusWasEnabled;
                if (_animationBannerText != null) _animationBannerText.enabled = _wallAnimationWasEnabled;
                if (_lastDiscardText != null) _lastDiscardText.enabled = _wallDiscardWasEnabled;
                if (_doraIndicatorsText != null) _doraIndicatorsText.enabled = _wallDoraWasEnabled;
                if (_sessionInfoText != null) _sessionInfoText.enabled = _wallSessionWasEnabled;
                if (_controlStatusText != null) _controlStatusText.enabled = _wallControlTextWasEnabled;
                if (_uiModeToggleButton != null) _uiModeToggleButton.gameObject.SetActive(_wallUiToggleWasActive);
                if (_backButton != null) _backButton.gameObject.SetActive(_wallBackWasActive);
                if (_releaseControlButton != null) _releaseControlButton.gameObject.SetActive(_wallReleaseWasActive);
                if (_claimControlButton != null) _claimControlButton.gameObject.SetActive(_wallClaimWasActive);
                if (_turnCountdownText != null && _wallCountdownMoved)
                {
                    SetAnchoredRect(_turnCountdownText.rectTransform, new Vector2(0.5f, 0.5f), new Vector2(0.5f, 0.5f), _wallCountdownSavedPos, _wallCountdownSavedSize);
                    _wallCountdownMoved = false;
                }
            }
            if (_latestView != null)
            {
                RenderActionButtons(_latestView);
                if (!open) RenderOwnHand(_latestView);
            }
        }

        private void ApplyWallOverlaySuppression()
        {
            if (_statusBannerText != null) _statusBannerText.enabled = false;
            if (_animationBannerText != null) _animationBannerText.enabled = false;
            if (_lastDiscardText != null) _lastDiscardText.enabled = false;
            if (_doraIndicatorsText != null) _doraIndicatorsText.enabled = false;
            if (_sessionInfoText != null) _sessionInfoText.enabled = false;
            if (_controlStatusText != null) _controlStatusText.enabled = false;
            if (_uiModeToggleButton != null) _uiModeToggleButton.gameObject.SetActive(false);
            if (_backButton != null) _backButton.gameObject.SetActive(false);
            if (_releaseControlButton != null) _releaseControlButton.gameObject.SetActive(false);
            if (_claimControlButton != null) _claimControlButton.gameObject.SetActive(false);
            if (_turnCountdownText != null && IsV3TableActive)
            {
                SetAnchoredRect(_turnCountdownText.rectTransform, new Vector2(1f, 1f), new Vector2(1f, 1f), new Vector2(-114f, -498f), new Vector2(215f, 26f));
                _turnCountdownText.textWrappingMode = TextWrappingModes.NoWrap;
            }
        }

        private void UpdateBeamSwapStatus()
        {
            var offer = _latestView?.Own?.Cheat?.BeamSwap;
            bool usable = _v3BeamActive && CanUseV3Beam(_latestView, _currentBeamOfferId);
            long seconds = offer?.Countdown != null ? (offer.Countdown.RemainingMilliseconds(_clientClock.MonotonicMilliseconds) + 999) / 1000 : 0;
            string timeText = offer?.HasDeadline == true ? $"剩余 {seconds} 秒" : "不限时";
            _v3TableView?.SetWallOfferStatus(usable,
                $"移花接木 · 已扣 10 点 · 余额 {_latestView?.Own?.Cheat?.CheatPoints ?? 0} · {timeText}",
                usable && _selectedBeamHandTile.HasValue && _latestView != null &&
                    PlayerTableV3Mapper.IsBeamCandidateSelectable(_latestView.Own, _latestView.Board, _selectedBeamCandidate), usable);
            if (_beamSwapStatusText != null)
            {
                string handStr = _selectedBeamHandTile.HasValue ? TileTextHelper.FormatTile(_selectedBeamHandTile.Value) : "未选";
                string slotStr = _selectedBeamCandidate != null
                    ? TileTextHelper.FormatBeamSwapSlotKind(_selectedBeamCandidate.SlotKind, _selectedBeamCandidate.SlotIndex)
                    : "未选";
                _beamSwapStatusText.text = $"手牌: {handStr} ◀ 交换 ▶ 目标: {slotStr}";
            }

            if (_confirmBeamSwapButton != null)
            {
                _confirmBeamSwapButton.interactable = _selectedBeamHandTile.HasValue && _selectedBeamCandidate != null;
            }
        }

        public void OnConfirmBeamSwapClicked()
        {
            ConfirmBeamSwap(_confirmBeamSwapButton?.gameObject);
        }

        private void ConfirmBeamSwap(GameObject? source)
        {
            if (!ConsumeInputLifecycle(source) || (IsV3TableActive &&
                (!_v3BeamActive || _v3TableView?.IsWallOpen != true || _latestView?.Own?.LocalWallPositions == null ||
                 !CanUseV3Beam(_latestView, _currentBeamOfferId)))) return;
            if (_latestView == null || !_selectedBeamHandTile.HasValue || _selectedBeamCandidate == null ||
                (IsV3TableActive && !PlayerTableV3Mapper.IsBeamCandidateSelectable(_latestView.Own, _latestView.Board, _selectedBeamCandidate))) return;

            var currentBeam = _latestView.Own?.Cheat?.BeamSwap;
            if (currentBeam == null || !string.Equals(currentBeam.OfferId, _currentBeamOfferId, StringComparison.Ordinal) ||
                (currentBeam.HasDeadline && (currentBeam.Countdown == null || currentBeam.Countdown.IsExpired(_clientClock.MonotonicMilliseconds))))
            {
                CloseBeamSwapDialog();
                _selectedBeamHandTile = null;
                _selectedBeamCandidate = null;
                UpdateStatusText("移花接木已过期");
                return;
            }

            var ownerContext = BuildOwnerContext();
            if (ownerContext == null) return;

            var selectOutcome = _interactionState.SelectBeamSwap(BeamSwapChoice.Swap, _selectedBeamHandTile.Value, _selectedBeamCandidate);
            if (!selectOutcome.Accepted)
            {
                UpdateStatusText($"移花接木选择失败: {FormatRejection(selectOutcome.Code)}");
                return;
            }

            var outcome = _interactionState.BuildIntent(TableIntentKind.SubmitBeamSwapChoice, ownerContext);
            if (outcome.Accepted && outcome.Intent != null)
            {
                _beamMotionReceipt = null;
                _beamMotionDiagnostic = 0;
                // A newly confirmed choice preempts any older draw or discard animation.
                // Do this while the wall is still interactive; after it is held for the
                // receipt, FastForwardMotion would correctly close that passive wall.
                if (_v3TableView?.HasActiveMotion == true) _v3TableView.FastForwardMotion();
                if (IsV3TableActive && _v3TableView != null && _latestView.Own?.Control != null &&
                    !_latestView.Own.Control.ControlledByComputer && !string.IsNullOrEmpty(_selectedBeamCandidate.CandidateId))
                {
                    var before = new List<uint>();
                    PlayerTableV3Mapper.BuildDisplayedClosedTiles(_latestView.Own, IsHandSortEnabled, before);
                    int slot = before.IndexOf(_selectedBeamHandTile.Value);
                    var poses = new V3MotionPose[before.Count];
                    var marks = new bool[before.Count];
                    var disabled = new bool[before.Count];
                    bool captured = true;
                    for (int i = 0; i < before.Count; i++)
                        if (!_v3TableView.TryCaptureOwnSlot(i, out poses[i], out marks[i], out disabled[i])) { captured = false; break; }
                    if (slot >= 0 && captured && _v3TableView.Graphic != null && _v3TableView.CurrentState != null &&
                        _v3TableView.CurrentState.Skin.scales.Length > 0 && _v3TableView.CurrentState.Skin.offsets.Length > 0 &&
                        _v3TableView.TryCaptureWallSlot((int)_selectedBeamCandidate.SlotKind, (int)_selectedBeamCandidate.SlotIndex,
                            _selectedBeamCandidate.CandidateId, out V3MotionPose wallPose))
                    {
                        _beamMotionReceipt = new BeamMotionReceipt { Request = outcome.Intent.Command.RequestId.Value,
                            Identity = _latestView.Identity, ControlEpoch = _latestView.Own.Control.ControlEpoch,
                            OfferId = currentBeam.OfferId, CandidateId = _selectedBeamCandidate.CandidateId,
                            SlotKind = _selectedBeamCandidate.SlotKind, SlotIndex = _selectedBeamCandidate.SlotIndex,
                            Outgoing = _selectedBeamHandTile.Value, VisibleIncoming = _selectedBeamCandidate.TileId,
                            Drawn = _latestView.Own.DrawnTileId, Before = before.ToArray(), HandPose = poses[slot],
                            BeforePoses = poses, BeforeMarked = marks, BeforeDisabled = disabled, Sorted = IsHandSortEnabled,
                            ViewRect = _v3TableView.Graphic.rectTransform.rect,
                            HandScale = _v3TableView.CurrentState.Skin.scales[0], HandOffset = _v3TableView.CurrentState.Skin.offsets[0],
                            WallPose = wallPose, Marked = marks[slot], Deadline = VisualOfferDeadline(currentBeam.HasDeadline, currentBeam.Countdown) };
                        _beamMotionDiagnostic = 1;
                    }
                }
                bool holdingWall = _beamMotionReceipt != null && _v3TableView?.HoldWallForConfirmedExchange() == true;
                if (holdingWall)
                {
                    _v3BeamActive = false;
                    _currentBeamOfferId = null;
                    _selectedBeamHandTile = null;
                    _selectedBeamCandidate = null;
                    _v3TableView!.SetWallOfferStatus(false, string.Empty, false, false);
                    RenderOwnHand(_latestView);
                }
                else CloseBeamSwapDialog();
                SubmitIntentAsync(outcome.Intent);
            }
            else
            {
                UpdateStatusText($"移花接木无法提交: {FormatRejection(outcome.Code)}");
            }
        }

        public void OnKeepBeamOriginalClicked()
        {
            KeepBeamOriginal(_keepBeamOriginalButton?.gameObject);
        }

        private void KeepBeamOriginal(GameObject? source)
        {
            if (!ConsumeInputLifecycle(source) || (IsV3TableActive &&
                (!_v3BeamActive || _v3TableView?.IsWallOpen != true || !CanUseV3Beam(_latestView, _currentBeamOfferId)))) return;
            if (_latestView == null) return;

            var currentBeam = _latestView.Own?.Cheat?.BeamSwap;
            if (currentBeam == null || !string.Equals(currentBeam.OfferId, _currentBeamOfferId, StringComparison.Ordinal) ||
                (currentBeam.HasDeadline && (currentBeam.Countdown == null || currentBeam.Countdown.IsExpired(_clientClock.MonotonicMilliseconds))))
            {
                CloseBeamSwapDialog();
                _selectedBeamHandTile = null;
                _selectedBeamCandidate = null;
                UpdateStatusText("移花接木已过期");
                return;
            }

            var ownerContext = BuildOwnerContext();
            if (ownerContext == null) return;

            var selectOutcome = _interactionState.SelectBeamSwap(BeamSwapChoice.KeepOriginal, null, null);
            if (!selectOutcome.Accepted)
            {
                UpdateStatusText($"保留原牌选择失败: {FormatRejection(selectOutcome.Code)}");
                return;
            }

            var outcome = _interactionState.BuildIntent(TableIntentKind.SubmitBeamSwapChoice, ownerContext);
            if (outcome.Accepted && outcome.Intent != null)
            {
                SubmitIntentAsync(outcome.Intent);
                CloseBeamSwapDialog();
            }
            else
            {
                UpdateStatusText($"移花接木无法提交: {FormatRejection(outcome.Code)}");
            }
        }

        public void OpenPreparationDialog()
        {
            if (!ConsumeInputLifecycle(_preparationButton?.gameObject)) return;
            if (_latestView?.Own?.Cheat?.Preparation == null) return;

            if (_preparationDialog != null) _preparationDialog.SetActive(true);
            UpdatePreparationDialog(_latestView.Own.Cheat.Preparation);
        }

        public void ClosePreparationDialog()
        {
            if (_preparationDialog != null) _preparationDialog.SetActive(false);
        }

        public void OnCancelPreparationClicked()
        {
            if (!ConsumeInputLifecycle(_cancelPreparationButton?.gameObject)) return;
            ClosePreparationDialog();
        }

        private void UpdatePreparationDialog(PlayerPreparationState? prep)
        {
            if (prep == null)
            {
                ClosePreparationDialog();
                return;
            }

            _seeThrough = prep.SeeThrough;

            if (_preparationInfoText != null)
            {
                _preparationInfoText.text = $"洗牌目标: {prep.Target} (耗费: {prep.ReservedPoints}点)";
            }

            UpdateSeeThroughDisplay(prep);
        }

        private void UpdateSeeThroughDisplay(PlayerPreparationState prep)
        {
            if (_seeThroughButton != null)
            {
                _seeThroughButton.interactable = prep.SeeThroughEnabled;
            }

            if (_seeThroughButtonText != null)
            {
                uint cost = prep.SeeThroughCost;
                string stateStr = _seeThrough ? "[开启]" : "[关闭]";
                _seeThroughButtonText.text = $"透视绝技{stateStr} (耗费: {cost}点)";
            }
        }

        public void OnToggleSeeThroughClicked()
        {
            if (!ConsumeInputLifecycle(_seeThroughButton?.gameObject)) return;
            if (_latestView?.Own?.Cheat?.Preparation == null) return;

            var prep = _latestView.Own.Cheat.Preparation;
            if (!prep.SeeThroughEnabled) return;

            _seeThrough = !_seeThrough;
            UpdateSeeThroughDisplay(prep);
        }

        public void OnConfirmPreparationClicked()
        {
            if (!ConsumeInputLifecycle(_confirmPreparationButton?.gameObject)) return;
            if (_latestView?.Own?.Cheat?.Preparation == null) return;

            var ownerContext = BuildOwnerContext();
            if (ownerContext == null) return;

            var selectOutcome = _interactionState.SelectPreparation(_seeThrough);
            if (!selectOutcome.Accepted)
            {
                UpdateStatusText($"码牌准备选择失败: {FormatRejection(selectOutcome.Code)}");
                return;
            }

            var outcome = _interactionState.BuildIntent(TableIntentKind.SubmitShufflePlan, ownerContext);
            if (outcome.Accepted && outcome.Intent != null)
            {
                SubmitIntentAsync(outcome.Intent);
                ClosePreparationDialog();
            }
            else
            {
                UpdateStatusText($"码牌准备无法提交: {FormatRejection(outcome.Code)}");
            }
        }

        public void OnNextRoundClicked()
        {
            if (!ConsumeInputLifecycle(_nextRoundButton?.gameObject)) return;
            if (_latestView == null) return;

            var ownerContext = BuildOwnerContext();
            if (ownerContext == null) return;

            var outcome = _interactionState.BuildIntent(TableIntentKind.NextRound, ownerContext);
            if (outcome.Accepted && outcome.Intent != null)
            {
                _riichiDeclarationMode = false;
                SubmitIntentAsync(outcome.Intent);
                RefreshInteractionUi(_latestView);
            }
            else
            {
                UpdateStatusText($"下一局无法提交: {FormatRejection(outcome.Code)}");
            }
        }

        public void OnClaimControlClicked()
        {
            if (!ConsumeInputLifecycle(_claimControlButton?.gameObject)) return;
            SubmitControlIntent(TableIntentKind.ClaimControl);
        }

        public void OnReleaseControlClicked()
        {
            if (!ConsumeInputLifecycle(_releaseControlButton?.gameObject)) return;
            SubmitControlIntent(TableIntentKind.ReleaseControl);
        }

        private void SubmitControlIntent(TableIntentKind kind)
        {
            if (_latestView == null)
            {
                UpdateStatusText("尚未同步确认牌桌状态");
                return;
            }

            TableCommandOwnerContext? owner = BuildOwnerContext();
            if (owner == null) return;

            TableInteractionOutcome outcome = _interactionState.BuildIntent(kind, owner);
            if (outcome.Accepted && outcome.Intent != null)
            {
                RenderControl(_latestView);
                SubmitIntentAsync(outcome.Intent);
            }
            else
            {
                UpdateStatusText($"控制权变更无法提交: {FormatRejection(outcome.Code)}");
                RenderControl(_latestView);
            }
        }

        public void OnBackButtonClicked()
        {
            if (!ConsumeInputLifecycle(_backButton?.gameObject)) return;
            if (LocalLiteRunContext.Enabled)
            {
                _ = ReturnLiteToMenuAsync();
                return;
            }
            _navigation?.BackToMenu();
        }

        private async Task ReturnLiteToMenuAsync()
        {
            if (_navigation is not ILocalLiteNavigation lite) return;
            bool returned = await lite.ReturnToMenuLiteAsync();
            if (!returned) UpdateStatusText("旧局未能安全关闭；新局已阻止启动。请保留本次数据与记录后退出。");
        }

        public void OnViewSettlementClicked()
        {
            if (!ConsumeInputLifecycle(_viewSettlementButton?.gameObject)) return;
            _onViewSettlement?.Invoke();
        }

        private async void SubmitIntentAsync(TableCommandIntent intent)
        {
            if (intent == null) return;
            var sink = _commandSink;
            string initialRequestId = intent.Command.RequestId.Value;
            string opName = FormatCommandKind(intent.Kind);

            if (sink == null || !sink.CanSubmit)
            {
                AbandonUnsent(intent, "服务通道不可用，命令未发送，可重试");
                return;
            }

            if (_latestView == null)
            {
                AbandonUnsent(intent, "牌桌状态已重置，命令未发送");
                return;
            }

            long initialGeneration = _latestView.Identity.Generation;
            string initialScopeId = _latestView.Identity.ScopeId;

            // Generation fence: a different sink generation means these bytes
            // were never handed to this transport. Clearing the pending intent
            // lets the user retry without retrying an unknown delivery.
            if (sink.Generation != initialGeneration)
            {
                Debug.LogWarning($"[TablePresenter] Sink generation ({sink.Generation}) != view generation ({initialGeneration}). Submission dropped.");
                AbandonUnsent(intent, "牌桌会话已切换，命令未发送，可重试");
                return;
            }

            var command = intent.Command;
            if (IsV3TableActive && _latestView.Identity.IsPrivateAuthorized && _latestView.Own?.Control != null &&
                !_latestView.Own.Control.ControlledByComputer && _latestView.Own.Cheat != null &&
                (command.Kind == CommandKind.SubmitTileMark || command.Kind == CommandKind.SubmitSleeveBloom ||
                 command.Kind == CommandKind.SubmitSleeveBloomChoice || command.Kind == CommandKind.SubmitSleeveBloomOffTurn ||
                 command.Kind == CommandKind.SubmitSleeveBloomOffTurnChoice || command.Kind == CommandKind.SubmitBeamSwap ||
                 command.Kind == CommandKind.SubmitBeamSwapChoice || command.Kind == CommandKind.ArmDrawCheat ||
                 (command.Kind == CommandKind.SubmitAction && _interactionState.Selection.Action?.Action == PlayerActionKind.DrawTile &&
                  _latestView.Own.Cheat.ArmedCheatKind != PlayerArmedDrawCheatKind.None)))
            {
                var fee = new CheatFeeReceipt { Request = initialRequestId, Kind = command.Kind, Identity = _latestView.Identity,
                    ControlEpoch = _latestView.Own.Control.ControlEpoch, Balance = _latestView.Own.Cheat.CheatPoints };
                foreach (PlayerCheatLedgerEntryState entry in _latestView.Own.Cheat.Ledger) fee.EntryIds.Add(entry.EntryId);
                _cheatFeeReceipt = fee;
            }
            UpdateStatusText($"已提交: {opName} (等待权威确认)...");
            RefreshInteractionUi(_latestView);
            IntentSubmitted?.Invoke(intent);

            using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(10));
            CommandSubmission submission;
            try
            {
                submission = await sink.SubmitAsync(command, cts.Token);
            }
            catch (Exception ex)
            {
                // Cancellation/timeout/channel failure may occur after the
                // durable outbox save or even after partial transport handoff.
                // No exception here proves the bytes were never enqueued, so
                // keep the original request id pending and require Client
                // reconciliation instead of retrying.
                Debug.LogWarning($"[TablePresenter] SubmitAsync exception for {opName}: {ex.Message}");
                MarkUnknownIfStillPending(initialRequestId, "提交结果未知，等待对账…");
                return;
            }

            // Main-thread guard.
            if (this == null || !gameObject.activeInHierarchy) return;

            if (!IsPendingRequest(initialRequestId))
            {
                return; // Pending was replaced/cleared by a confirmed state.
            }

            if (_latestView == null || _latestView.Identity.Generation != initialGeneration ||
                !string.Equals(_latestView.Identity.ScopeId, initialScopeId, StringComparison.Ordinal))
            {
                // The request may already have reached the host before the
                // binding changed. Keep the original pending request and mark
                // it unknown; never allocate a replacement request id here.
                MarkUnknownIfStillPending(initialRequestId, "会话在提交期间变更，结果未知，等待对账…");
                return;
            }

            bool deliveryUnknown = submission.Command.LastReceipt == Mahjong.Contracts.ReceiptStatus.Unknown ||
                                   (!submission.Sent &&
                                    !submission.WasDuplicate &&
                                    (submission.Command.NeedsReconciliation || submission.Command.DeliveryUnknown));
            if (deliveryUnknown)
            {
                MarkUnknownIfStillPending(initialRequestId, "提交结果未知，等待对账…");
                return;
            }

            if (submission.Command.LastReceipt == Mahjong.Contracts.ReceiptStatus.Rejected)
            {
                ClearSubmittedSleeveLatchIfRequest(initialRequestId);
                _interactionState.ApplyClientOutcome(TablePendingOutcome.Rejected);
                UpdateStatusText($"操作被服务器拒绝: {opName}");
            }

            RefreshInteractionUi(_latestView);
        }

        private bool IsPendingRequest(string requestId)
        {
            TablePendingIntent? pending = _interactionState.Pending;
            return pending != null &&
                   string.Equals(pending.Intent.Command.RequestId.Value, requestId, StringComparison.Ordinal);
        }

        private void AbandonUnsent(TableCommandIntent intent, string status)
        {
            string abandonedRequestId = intent.Command.RequestId.Value;
            if (!IsPendingRequest(abandonedRequestId))
            {
                return;
            }

            ClearSubmittedSleeveLatchIfRequest(abandonedRequestId);
            ClearPendingCheatVisual(abandonedRequestId);
            _interactionState.ApplyClientOutcome(TablePendingOutcome.Abandoned);
            UpdateStatusText(status);
            if (_latestView != null)
            {
                RefreshInteractionUi(_latestView);
            }
        }

        private void MarkUnknownIfStillPending(string requestId, string status)
        {
            if (!IsPendingRequest(requestId))
            {
                return;
            }

            _interactionState.MarkDeliveryUnknown();
            ClearPendingCheatVisual(requestId);
            UpdateStatusText(status);
            if (_latestView != null)
            {
                RefreshInteractionUi(_latestView);
            }
        }

        private void ClearPendingCheatVisual(string requestId)
        {
            if (_beamMotionReceipt != null && string.Equals(_beamMotionReceipt.Request, requestId, StringComparison.Ordinal))
            { _beamMotionReceipt = null; _v3TableView?.CloseWall(); }
            if (_sleeveMotionReceipt != null && string.Equals(_sleeveMotionReceipt.Request, requestId, StringComparison.Ordinal)) _sleeveMotionReceipt = null;
            if (_cheatFeeReceipt != null && string.Equals(_cheatFeeReceipt.Request, requestId, StringComparison.Ordinal)) _cheatFeeReceipt = null;
            if (_markMotionReceipt != null && string.Equals(_markMotionReceipt.Request, requestId, StringComparison.Ordinal)) _markMotionReceipt = null;
        }

        private TableCommandOwnerContext? BuildOwnerContext()
        {
            if (_latestView == null ||
                !_latestView.Identity.IsPrivateAuthorized ||
                string.IsNullOrWhiteSpace(_latestView.Identity.ScopeId))
            {
                return null;
            }
            return new TableCommandOwnerContext(
                requestId: new RequestId(Guid.NewGuid().ToString("N")),
                scopeId: new RequestScopeId(_latestView.Identity.ScopeId),
                expectedStateVersion: new StateVersion(_latestView.Identity.StateVersion),
                ownerEpoch: new OwnerEpoch(_latestView.Identity.OwnerEpoch));
        }

        private void UpdateCountdown()
        {
            var view = _latestView;
            if (view?.Own?.Cheat != null)
            {
                var cheat = view.Own.Cheat;
                var sleeve = cheat.ImmediateSleeveBloom ?? cheat.OffTurnSleeveBloom;
                if (_sleeveBloomDialog != null && _sleeveBloomDialog.activeInHierarchy &&
                    _sleeveBloomStatusText != null && sleeve != null)
                {
                    _sleeveBloomStatusText.text = FormatSleeveStatusHeader(sleeve);
                }
                if (IsV3TableActive && _cheatPointsText != null && sleeve != null && sleeve.HasDeadline &&
                    _cheatPanelRoot != null && _cheatPanelRoot.activeSelf)
                {
                    _cheatPointsText.text = FormatV3CheatSummary(cheat, sleeve);
                }
            }

            if (_turnCountdownText == null) return;

            var countdown = view?.Own?.Decision?.Countdown;
            var clock = view?.Clock(view.Identity.Seat);
            if (countdown == null)
            {
                _turnCountdownText.text = "思考时间 -";
                _turnCountdownText.color = Color.white;
                return;
            }

            long totalMs = countdown.RemainingMilliseconds(_clientClock.MonotonicMilliseconds);
            if (clock != null && clock.DecisionSeat == clock.Seat && clock.DecisionDeadline != null)
            {
                // The clock projection carries the reserve before this decision's time is charged.
                long reserveMs = Math.Min(totalMs, clock.ReserveRemainingMilliseconds);
                long turnMs = totalMs - reserveMs;
                _turnCountdownText.text = $"本回合 {turnMs / 1000f:F1}秒  |  本局储备 {reserveMs / 1000f:F1}秒";
            }
            else
            {
                _turnCountdownText.text = $"思考时间 {totalMs / 1000f:F1}秒";
            }
            _turnCountdownText.color = totalMs <= 3_000L ? Color.red : Color.green;
        }

        private void UpdateAnimationBanner()
        {
            if (LatestViewSupersededByAcceptedAuthority())
            {
                _animationQueue.Clear();
                ClearAnimationBanner();
                ScrubPrivateDisplay();
                return;
            }

            if (AnimationsSuspended ||
                _sessionViewDetachedForLifecycle ||
                _latestView == null ||
                !_latestView.Identity.IsPrivateAuthorized ||
                _latestView.Own == null)
            {
                ClearAnimationBanner();
                return;
            }

            if (_animationQueue.PendingCount > 0 && _animationBannerTimer <= 0f)
            {
                if (_animationQueue.TryDequeue(out var anim) && anim != null && _animationBannerText != null)
                {
                    string tileStr = anim.TileId.HasValue ? $": {TileTextHelper.FormatTile(anim.TileId.Value)}" : "";
                    _animationBannerText.text = $"[动画播报] 座位{anim.Seat} {FormatAnimationKind(anim.Kind)}{tileStr}";
                    _animationBannerText.gameObject.SetActive(true);
                    _animationBannerTimer = AnimationDisplayDuration;
                }
            }

            if (_animationBannerTimer > 0f)
            {
                _animationBannerTimer -= Time.deltaTime;
                if (_animationBannerTimer <= 0f && _animationBannerText != null)
                {
                    _animationBannerText.gameObject.SetActive(false);
                }
            }
        }

        private static string FormatAnimationKind(TableAnimationKind kind)
        {
            return kind switch
            {
                TableAnimationKind.OwnDraw => "摸牌",
                TableAnimationKind.Draw => "摸牌",
                TableAnimationKind.Discard => "打牌",
                TableAnimationKind.Meld => "副露鸣牌",
                TableAnimationKind.Riichi => "立直",
                TableAnimationKind.Win => "和牌",
                TableAnimationKind.Dora => "翻开宝牌指示牌",
                TableAnimationKind.CheatPoints => "出千点变动",
                TableAnimationKind.SleeveBloomResolved => "袖里藏花调换",
                TableAnimationKind.BeamSwapResolved => "移花接木完成",
                TableAnimationKind.Deal => "发牌",
                TableAnimationKind.Settlement => "局末结算",
                TableAnimationKind.RoundEnd => "单局结束",
                TableAnimationKind.MatchEnd => "半庄结束",
                _ => "事件"
            };
        }

        private static string FormatCommandKind(CommandKind kind)
        {
            return kind switch
            {
                CommandKind.SubmitAction => "打牌/鸣牌",
                CommandKind.SubmitTileMark => "落汗标记",
                CommandKind.SubmitSleeveBloom => "发动袖里藏花",
                CommandKind.SubmitSleeveBloomChoice => "袖牌调换",
                CommandKind.SubmitSleeveBloomOffTurn => "鸣牌发动袖里藏花",
                CommandKind.SubmitSleeveBloomOffTurnChoice => "鸣牌袖牌调换",
                CommandKind.SubmitBeamSwap => "发动移花接木",
                CommandKind.SubmitBeamSwapChoice => "移花接木调换",
                CommandKind.ArmDrawCheat => "开启千术",
                CommandKind.SubmitShufflePlan => "码牌准备计划",
                CommandKind.NextRound => "进入下一局",
                CommandKind.ClaimControl => "收回控制权",
                CommandKind.ReleaseControl => "托管给电脑",
                _ => "操作"
            };
        }

        private static string FormatSleeveMode(string mode)
        {
            return mode switch
            {
                "IMMEDIATE" => "自家摸牌调换",
                "OFF_TURN" => "别家舍牌偷换",
                _ => mode
            };
        }

        private static string FormatSleeveDrawKind(PlayerSleeveBloomDrawKind drawKind)
        {
            return drawKind switch
            {
                PlayerSleeveBloomDrawKind.DealExtra => "配牌补花",
                PlayerSleeveBloomDrawKind.Normal => "普通摸牌",
                PlayerSleeveBloomDrawKind.Rinshan => "岭上开花摸牌",
                _ => "未知摸牌"
            };
        }

        private static string FormatRejectionReason(string reasonCode)
        {
            if (string.IsNullOrEmpty(reasonCode)) return "操作未获批准";
            return reasonCode switch
            {
                "RULE_VIOLATION" => "规则判定不符",
                "NOT_YOUR_TURN" => "非自家摸打轮次",
                "DECISION_EXPIRED" => "出牌思考超时",
                "DEAL_EXTRA_DRAW" => "庄家发牌时的第十四张牌不能发动这项千术",
                "CHEAT_ALREADY_USED_THIS_TURN" => "本次摸牌已经发动过千术",
                "INSUFFICIENT_CHEAT_POINTS" or "CHEAT_INSUFFICIENT_FUNDS" => "千术点数不足",
                "INVALID_TARGET" => "目标对象无效",
                "CONCURRENCY_CONFLICT" => "操作时序冲突",
                "ALREADY_PROCESSED" => "已处理过相同操作",
                "STALE_ARM_REVISION" => "开启状态已过期，请以最新状态为准",
                "TARGET_DRAW_ALREADY_COMMITTED" => "目标摸牌已完成，请重新开启",
                "RIICHI_LOCKED" => "立直后不可使用此操作",
                "CHEAT_OFFER_PENDING" => "请先完成当前千术候选选择",
                "NO_CANDIDATE" or "NO_WALL_CANDIDATE" => "当前无合法候选，已免扣费解除",
                _ => "服务器未批准此操作"
            };
        }

        private static string FormatSkipReason(string skipReason)
        {
            return skipReason switch
            {
                "FREE_SKIP_NO_CANDIDATE" => "当前摸牌无合法候选，待发千术已免费解除",
                "FREE_SKIP_INSUFFICIENT_FUNDS" => "千术点数不足10点，待发千术已免费解除",
                "FREE_SKIP_RIICHI_LOCKED" => "立直后移花接木待发状态已免费解除",
                "FREE_SKIP_NOT_EXECUTED" => "未触发实际取牌，待发千术已免费解除",
                "CANCELLED_ON_FOUR_KANS" => "四杠散了流局，待发千术已解除且未扣费",
                "CANCELLED_ON_TAKEOVER" => "托管切换，已自动取消未触发的千术",
                _ => "待发千术已免费解除"
            };
        }

        private static string FormatRejection(string code)
        {
            return code switch
            {
                TableInteractionCodes.AlreadyPending => "操作正在处理中",
                TableInteractionCodes.PendingConflict => "存在冲突的操作正在处理中",
                TableInteractionCodes.NoPending => "无待处理操作",
                TableInteractionCodes.SelectionRequired => "请完成所有必要选择",
                TableInteractionCodes.SelectionExpired => "操作决策时间已耗尽",
                TableInteractionCodes.NotACandidate => "所选牌不在有效候选内",
                TableInteractionCodes.StaleSelection => "之前的选择已失效，请重新选择",
                TableInteractionCodes.NotSubmittable => "当前状态不允许提交",
                TableInteractionCodes.NoConfirmedView => "尚未同步确认牌桌状态",
                TableInteractionCodes.NoPrivateView => "尚未获得私有授权状态",
                TableInteractionCodes.StaleGeneration => "会话已重置，请重试",
                TableInteractionCodes.StaleBinding => "会话绑定已变更",
                TableInteractionCodes.StaleState => "牌桌状态已推进",
                TableInteractionCodes.IdentityMismatch => "玩家身份不匹配",
                TableInteractionCodes.InvalidIntentKind => "不支持的操作类型",
                TableInteractionCodes.InvalidConfirmedData => "权威确认数据异常",
                TableCommandIntentFactory.ControlStateUnavailable => "控制状态不可用",
                TableCommandIntentFactory.ControlAlreadyAutomated => "本座位已托管给电脑",
                TableCommandIntentFactory.ControlAlreadyHuman => "本座位已由本人控制",
                TableCommandIntentFactory.ControlAutomated => "本座位由电脑控制，请先收回控制权",
                TableInteractionCodes.PendingCleared => "待处理操作已被清除",
                TableInteractionCodes.Applied => "操作已应用",
                TableInteractionCodes.SelectionCleared => "选择已清除",
                _ => "操作无法执行，请重试"
            };
        }

        private void UpdateStatusText(string message)
        {
            if (_statusBannerText != null)
            {
                _statusBannerText.text = message;
                _statusBannerText.gameObject.SetActive(true);
            }
        }

        public void CloseAllCheatDialogs()
        {
            ClearSubmittedSleeveLatch();
            _v3BeamActive = false;
            _v3OpenedBeamOfferId = null;
            _v3TableView?.SetWallOfferStatus(false, string.Empty, false, false);
            _v3TableView?.CloseWall();
            if (_tileMarkDialog != null) _tileMarkDialog.SetActive(false);
            CloseSleeveBloomDialog();
            if (_beamSwapDialog != null) _beamSwapDialog.SetActive(false);
            if (_preparationDialog != null) _preparationDialog.SetActive(false);
            if (_candidateSelectionPanel != null) _candidateSelectionPanel.SetActive(false);
            _currentSleeveOfferId = null;
            _currentBeamOfferId = null;
        }

        public void ScrubPrivateDisplay()
        {
            _sleeveRevealKey = string.Empty;
            CloseSleeveBloomDialog();
            _markMotionReceipt = null;
            _cheatFeeReceipt = null;
            _beamMotionReceipt = null;
            _sleeveMotionReceipt = null;
            ClearCheatFeeFlash();
            _v3TableView?.CancelMarkPulse();
            _displayedClosedTiles.Clear();
            if (_handTileButtons != null)
            {
                for (int i = 0; i < _handTileButtons.Length; i++)
                {
                    if (_handTileButtons[i] != null)
                    {
                        TileFaceSprites.Hide(_handTileButtons[i].transform);
                        _handTileButtons[i].gameObject.SetActive(false);
                    }
                    if (_handTileMarkBadges != null && i < _handTileMarkBadges.Length && _handTileMarkBadges[i] != null)
                        _handTileMarkBadges[i].SetActive(false);
                    if (_handTileTexts != null && i < _handTileTexts.Length && _handTileTexts[i] != null)
                        _handTileTexts[i].text = string.Empty;
                }
            }
            if (_drawnTileButton != null)
            {
                TileFaceSprites.Hide(_drawnTileButton.transform);
                _drawnTileButton.gameObject.SetActive(false);
            }
            if (_drawnTileText != null) _drawnTileText.text = string.Empty;
            if (_drawnTileMarkBadge != null) _drawnTileMarkBadge.SetActive(false);

            if (_tileMarkStatusText != null) _tileMarkStatusText.text = string.Empty;
            if (_sleeveBloomStatusText != null) _sleeveBloomStatusText.text = string.Empty;
            if (_sleeveTileDisplayText != null) _sleeveTileDisplayText.text = string.Empty;
            if (_beamSwapStatusText != null) _beamSwapStatusText.text = string.Empty;
            if (_beamSlotTexts != null)
            {
                for (int i = 0; i < _beamSlotTexts.Length; i++)
                    if (_beamSlotTexts[i] != null) _beamSlotTexts[i].text = string.Empty;
            }

            _tileMarkSelectedTiles.Clear();
            _selectedBeamHandTile = null;
            _selectedBeamCandidate = null;
            _tileMarkSelectionEpoch = null;
            _tileMarkSelectionDecisionId = null;
            _tileMarkSelectionRoundId = null;
            ClearArmedV3Slot();
            _v3OpponentSlotTracker.Clear();
            if (_ownHandPanelRoot != null) _ownHandPanelRoot.SetActive(false);
            _v3TableView?.CloseOpponentBubble();
            _v3TableView?.ClearOwnHand();
        }

        private void UpdatePublicSeatSplitDrawHints(
            bool isBaseline,
            PlayerTableViewState? previous,
            PlayerTableViewState current,
            ClientVisibleEventMapping? mapping)
        {
            if (!current.Board.HasData || (isBaseline && (previous == null ||
                !SameBindingIdentity(previous.Identity, current.Identity) ||
                previous.Identity.RoundId != current.Identity.RoundId)))
            {
                for (int s = 0; s < 4; s++) _publicSeatSplitDrawHints[s] = null;
                return;
            }

            if (previous != null && previous.Board.HasData)
            {
                for (int s = 0; s < 4; s++)
                {
                    PlayerSeatState? prevSeat = previous.Seat(s);
                    PlayerSeatState? currSeat = current.Seat(s);
                    if (prevSeat == null || currSeat == null || !prevSeat.HasPublicData || !currSeat.HasPublicData ||
                        currSeat.Discards.Count != prevSeat.Discards.Count ||
                        currSeat.Melds.Count != prevSeat.Melds.Count ||
                        currSeat.HandCount != prevSeat.HandCount)
                        _publicSeatSplitDrawHints[s] = null;
                }
            }

            if (mapping != null && mapping.AnimatedEvents != null && mapping.AnimatedEvents.Count > 0)
            {
                for (int i = 0; i < mapping.AnimatedEvents.Count; i++)
                {
                    ConfirmedVisibleEvent ev = mapping.AnimatedEvents[i];
                    int s = ev.Seat;
                    if (s < 0 || s > 3) continue;

                    if (ev.Kind == ConfirmedVisibleEventKind.TileDrawn || ev.Kind == ConfirmedVisibleEventKind.RinshanDraw)
                    {
                        _publicSeatSplitDrawHints[s] = true;
                    }
                    else if (ev.Kind == ConfirmedVisibleEventKind.TileDiscarded ||
                             ev.Kind == ConfirmedVisibleEventKind.ChiDeclared ||
                             ev.Kind == ConfirmedVisibleEventKind.PonDeclared ||
                             ev.Kind == ConfirmedVisibleEventKind.KanDeclared ||
                             ev.Kind == ConfirmedVisibleEventKind.TileDealt)
                    {
                        _publicSeatSplitDrawHints[s] = false;
                    }
                }
            }
        }

        private static bool ConfirmedCallMatchesMeld(ConfirmedVisibleEvent ev, PlayerMeldState meld)
        {
            Mahjong.Contracts.MeldView? body = ev.Meld;
            if (body == null || body.FromSeat != meld.FromSeat || body.CalledTileId != meld.CalledTileId ||
                body.TileIds.Count != meld.TileIds.Count || !new HashSet<uint>(body.TileIds).SetEquals(meld.TileIds)) return false;
            return (meld.Kind == PlayerMeldKind.Chi && body.Type == ProtocolMeldType.Chi) ||
                   (meld.Kind == PlayerMeldKind.Pon && body.Type == ProtocolMeldType.Pon) ||
                   (meld.Kind == PlayerMeldKind.OpenKan && body.Type == ProtocolMeldType.OpenKan && ev.KanType == ProtocolMeldType.OpenKan) ||
                   (meld.Kind == PlayerMeldKind.ClosedKan && body.Type == ProtocolMeldType.ClosedKan && ev.KanType == ProtocolMeldType.ClosedKan) ||
                   (meld.Kind == PlayerMeldKind.AddedKan && body.Type == ProtocolMeldType.AddedKan && ev.KanType == ProtocolMeldType.AddedKan);
        }

        public void ClearAll()
        {
            _latestView = null;
            _animationQueue?.Drain();
            _interactionState?.ClearSelection();
            _animationBannerTimer = 0f;
            if (_animationBannerText != null)
            {
                _animationBannerText.text = string.Empty;
                _animationBannerText.gameObject.SetActive(false);
            }
            if (_statusBannerText != null)
            {
                _statusBannerText.text = string.Empty;
                _statusBannerText.gameObject.SetActive(false);
            }
            CloseAllCheatDialogs();
            CloseCandidateSelectionPanel();

            _currentBeamOfferId = null;
            _currentSleeveOfferId = null;
            _presentedActionOptions.Clear();
            _lastDecisionId = null;
            _renderedDecisionExpiredDecisionId = null;
            for (int s = 0; s < 4; s++) _publicSeatSplitDrawHints[s] = null;
            _lastControlEpoch = null;
            _lastRoundId = null;
            _sleeveBeforeDraw = false;
            _riichiDeclarationMode = false;
            _automaticSettlementRoundId = null;
            ResetLiteDoubleClick();
            _lastOwnerEpoch = null;
            _lastDisplayedSkipReason = null;
            SetControlButtons(visible: false, claimInteractable: false, releaseInteractable: false);
            SetControlStatus(string.Empty);

            if (_candidateOptionTexts != null)
            {
                for (int i = 0; i < _candidateOptionTexts.Length; i++)
                    if (_candidateOptionTexts[i] != null) _candidateOptionTexts[i].text = string.Empty;
            }

            ScrubPrivateDisplay();
            _v3OpponentSlotTracker.Clear();
            _v3TableView?.CloseOpponentBubble();
            ResetAllViews();
        }

        private void ResetAllViews()
        {
            if (_sessionInfoText != null) _sessionInfoText.text = "等待房间同步...";
            if (_roundStatusText != null) _roundStatusText.text = "-";
            if (_wallRemainingText != null) _wallRemainingText.text = "-";
            if (_doraIndicatorsText != null) _doraIndicatorsText.text = "-";
            if (_lastDiscardText != null) _lastDiscardText.text = "-";
            if (_turnCountdownText != null) _turnCountdownText.text = "-";
            if (_cheatPointsText != null) _cheatPointsText.text = "-";

            for (int i = 0; i < _seatViews.Length; i++)
            {
                _seatViews[i]?.Clear();
            }
            _v3TableView?.Clear();
        }

        private void EnsureLocalLiteV3Setup()
        {
            if (!(LocalLiteRunContext.Enabled || _localLitePresentationRequested)) return;

            CaptureOriginalHeaderAndControlLayout();

            if (_v3TableView == null)
            {
                _v3Resources ??= V3TableThemeLoader.Load();
                var rootGo = new GameObject("V3TableRoot", typeof(RectTransform));
                rootGo.transform.SetParent(transform, false);
                rootGo.transform.SetAsFirstSibling();
                _v3TableView = rootGo.AddComponent<V3TableView>();
                TMP_FontAsset? font = _roundStatusText != null
                    ? _roundStatusText.font
                    : _sessionInfoText != null ? _sessionInfoText.font : null;
                _v3TableView.Initialize(_v3Resources, font, renderOwnHand: true);
                _v3TableView.OwnTileSlotClicked += OnV3OwnTileSlotClicked;
                _v3TableView.OwnTileSlotPointerDown += OnV3OwnTileSlotPointerDown;
                _v3TableView.WallSlotClicked += OnV3WallSlotClicked;
                _v3TableView.WallToggleRequested += TryToggleV3Wall;
                _v3TableView.WallConfirmRequested += OnV3WallConfirmRequested;
                _v3TableView.WallTileDropped += OnV3WallTileDropped;
                _v3TableView.WallKeepRequested += OnV3WallKeepRequested;
                _v3TableView.WallClearSelectionRequested += OnV3WallClearSelectionRequested;
                _v3TableView.WallModeRequested += OnV3WallModeRequested;
                _v3TableView.WallVisibilityChanged += OnV3WallVisibilityChanged;
            }
            if (LocalLiteRunContext.Enabled && _v3TableView != null && _v3TableView.MotionMode != LocalLiteRunContext.MotionMode)
            {
                _v3TableView.SetMotionMode(LocalLiteRunContext.MotionMode);
            }
            EnsureHandSortButton();

            if (_uiModeToggleButton == null)
            {
                Button? template = _backButton != null ? _backButton : _cancelSelectionButton;
                if (template != null)
                {
                    _uiModeToggleButton = Instantiate(template, transform);
                    _uiModeToggleButton.name = "LocalLiteUiToggleButton";
                    _uiModeToggleButton.onClick.RemoveAllListeners();
                    _uiModeToggleButton.onClick.AddListener(OnToggleUiModeClicked);
                    var rect = _uiModeToggleButton.GetComponent<RectTransform>();
                    rect.anchorMin = rect.anchorMax = new Vector2(0.5f, 0.5f);
                    rect.pivot = new Vector2(0.5f, 0.5f);
                    rect.anchoredPosition = new Vector2(-580f, 224f);
                    rect.sizeDelta = new Vector2(90f, 34f);
                    SetButtonActive(_uiModeToggleButton, true);
                }
            }

            ApplyTableUiMode();
        }

        private void CaptureOriginalHeaderAndControlLayout()
        {
            if (_v3OriginalGeometryCaptured) return;
            _v3OriginalGeometryCaptured = true;
            CaptureRectAndAnchors(_sessionInfoText?.rectTransform, out _origSessionPos, out _origSessionSize, out _origSessionAnchors);
            CaptureRect(_turnCountdownText?.rectTransform, out _origCountdownPos, out _origCountdownSize);
            CaptureRect(_doraIndicatorsText?.rectTransform, out _origDoraPos, out _origDoraSize);
            CaptureRect(_lastDiscardText?.rectTransform, out _origLastDiscardPos, out _origLastDiscardSize);
            CaptureRectAndAnchors(_controlStatusText?.rectTransform, out _origControlStatusPos, out _origControlStatusSize, out _origControlStatusAnchors);
            CaptureRectAndAnchors(_releaseControlButton != null ? _releaseControlButton.GetComponent<RectTransform>() : null, out _origReleaseControlPos, out _origReleaseControlSize, out _origReleaseControlAnchors);
            CaptureRectAndAnchors(_claimControlButton != null ? _claimControlButton.GetComponent<RectTransform>() : null, out _origClaimControlPos, out _origClaimControlSize, out _origClaimControlAnchors);
            CaptureRectAndAnchors(_viewSettlementButton != null ? _viewSettlementButton.GetComponent<RectTransform>() : null, out _origViewSettlementPos, out _origViewSettlementSize, out _origViewSettlementAnchors);
            CaptureRect(_cheatPanelRoot != null ? _cheatPanelRoot.GetComponent<RectTransform>() : null, out _origCheatPanelPos, out _origCheatPanelSize);
            CaptureRect(_cheatPointsText?.rectTransform, out _origCheatPointsPos, out _origCheatPointsSize);
            CaptureRect(_tileMarkButton != null ? _tileMarkButton.GetComponent<RectTransform>() : null, out _origTileMarkPos, out _origTileMarkSize);
            CaptureRect(_sleeveBloomButton != null ? _sleeveBloomButton.GetComponent<RectTransform>() : null, out _origSleeveBloomPos, out _origSleeveBloomSize);
            CaptureRect(_beamSwapButton != null ? _beamSwapButton.GetComponent<RectTransform>() : null, out _origBeamSwapPos, out _origBeamSwapSize);
            CaptureRect(_tileMarkDialog != null ? _tileMarkDialog.GetComponent<RectTransform>() : null, out _origTileMarkDialogPos, out _origTileMarkDialogSize);
            Image? tmBg = _tileMarkDialog != null ? _tileMarkDialog.GetComponent<Image>() : null;
            if (tmBg != null) { _origTileMarkDialogColor = tmBg.color; _origTileMarkDialogColorCaptured = true; }
            CaptureRect(_tileMarkStatusText?.rectTransform, out _origTileMarkStatusPos, out _origTileMarkStatusSize);
            CaptureRect(_confirmTileMarkButton != null ? _confirmTileMarkButton.GetComponent<RectTransform>() : null, out _origConfirmTileMarkPos, out _origConfirmTileMarkSize);
            CaptureRect(_cancelTileMarkButton != null ? _cancelTileMarkButton.GetComponent<RectTransform>() : null, out _origCancelTileMarkPos, out _origCancelTileMarkSize);
            CaptureRect(_sleeveBloomDialog != null ? _sleeveBloomDialog.GetComponent<RectTransform>() : null, out _origSleeveBloomDialogPos, out _origSleeveBloomDialogSize);
            Image? sbBg = _sleeveBloomDialog != null ? _sleeveBloomDialog.GetComponent<Image>() : null;
            if (sbBg != null) { _origSleeveBloomDialogColor = sbBg.color; _origSleeveBloomDialogColorCaptured = true; }
            CaptureRect(_sleeveBloomStatusText?.rectTransform, out _origSleeveStatusPos, out _origSleeveStatusSize);
            CaptureRect(_sleeveTileDisplayText?.rectTransform, out _origSleeveDisplayPos, out _origSleeveDisplaySize);
            CaptureRect(_sleeveStoreButton != null ? _sleeveStoreButton.GetComponent<RectTransform>() : null, out _origSleeveStorePos, out _origSleeveStoreSize);
            CaptureRect(_sleeveSwapButton != null ? _sleeveSwapButton.GetComponent<RectTransform>() : null, out _origSleeveSwapPos, out _origSleeveSwapSize);
            CaptureRect(_sleevePassButton != null ? _sleevePassButton.GetComponent<RectTransform>() : null, out _origSleevePassPos, out _origSleevePassSize);
            CaptureRect(_cancelSleeveButton != null ? _cancelSleeveButton.GetComponent<RectTransform>() : null, out _origCancelSleevePos, out _origCancelSleeveSize);
            CaptureRect(_sleeveThirdButton != null ? _sleeveThirdButton.GetComponent<RectTransform>() : null, out _origSleeveThirdPos, out _origSleeveThirdSize);
            CaptureRect(_actionPanelRoot != null ? _actionPanelRoot.GetComponent<RectTransform>() : null, out _origActionPanelPos, out _origActionPanelSize);
            Image? actionPanelBg = _actionPanelRoot != null ? _actionPanelRoot.GetComponent<Image>() : null;
            _origActionPanelRaycastTarget = actionPanelBg == null || actionPanelBg.raycastTarget;
            if (actionPanelBg != null)
            {
                _origActionPanelColor = actionPanelBg.color;
                _origActionPanelColorCaptured = true;
            }
            _origActionButtonRects.Clear();
            _origActionButtonColors.Clear();
            Button?[] actionBtns =
            {
                _discardButton, _riichiButton, _chiButton, _ponButton, _kanButton,
                _tsumoButton, _ronButton, _passButton, _cancelSelectionButton, _specialActionButton
            };
            for (int i = 0; i < actionBtns.Length; i++)
            {
                Button? b = actionBtns[i];
                CaptureRect(b != null ? b.GetComponent<RectTransform>() : null, out Vector2 bPos, out Vector2 bSize);
                _origActionButtonRects.Add((b, bPos, bSize));
                Image? bImg = b != null ? b.GetComponent<Image>() : null;
                _origActionButtonColors.Add((b, bImg != null ? bImg.color : Color.white));
            }
            CaptureRect(_candidateSelectionPanel != null ? _candidateSelectionPanel.GetComponent<RectTransform>() : null, out _origCandidatePanelPos, out _origCandidatePanelSize);
            Image? candBg = _candidateSelectionPanel != null ? _candidateSelectionPanel.GetComponent<Image>() : null;
            if (candBg != null)
            {
                _origCandidatePanelColor = candBg.color;
                _origCandidatePanelColorCaptured = true;
            }
            CaptureRect(_cancelCandidateOptionButton != null ? _cancelCandidateOptionButton.GetComponent<RectTransform>() : null, out _origCancelCandidatePos, out _origCancelCandidateSize);
            _origCandidateButtonRects.Clear();
            for (int i = 0; i < _candidateOptionButtons.Length; i++)
            {
                Button? cb = _candidateOptionButtons[i];
                CaptureRect(cb != null ? cb.GetComponent<RectTransform>() : null, out Vector2 cbPos, out Vector2 cbSize);
                Image? cbImg = cb != null ? cb.GetComponent<Image>() : null;
                _origCandidateButtonRects.Add((cb, cbPos, cbSize, cbImg != null ? cbImg.color : Color.white));
            }
            CaptureRect(_statusBannerText?.rectTransform, out _origStatusBannerPos, out _origStatusBannerSize);
            CaptureRect(_animationBannerText?.rectTransform, out _origAnimationBannerPos, out _origAnimationBannerSize);
            Transform? bg = transform.parent?.parent?.Find("Background");
            _canvasBackgroundImage = bg != null ? bg.GetComponent<Image>() : null;
            if (_canvasBackgroundImage != null) _origCanvasBackgroundColor = _canvasBackgroundImage.color;
        }

        private static void CaptureRect(RectTransform? rt, out Vector2 pos, out Vector2 size)
        {
            if (rt != null)
            {
                pos = rt.anchoredPosition;
                size = rt.sizeDelta;
            }
            else
            {
                pos = Vector2.zero;
                size = Vector2.zero;
            }
        }

        private void ApplyTableUiMode()
        {
            bool liteActive = LocalLiteRunContext.Enabled || _localLitePresentationRequested;
            bool useV3 = liteActive && !LocalLiteRunContext.UseLegacyTableUi && _v3TableView != null;

            if (_v3TableView != null)
            {
                if (!useV3)
                {
                    _v3TableView.CloseOpponentBubble();
                    _v3OpponentSlotTracker.Clear();
                }
                _v3TableView.gameObject.SetActive(useV3);
                _v3TableView.SetRenderOwnHand(useV3);
            }

            if (_uiModeToggleButton != null)
            {
                _uiModeToggleButton.gameObject.SetActive(liteActive);
                SetActionLabel(_uiModeToggleButton, useV3 ? "原版桌面" : "新版牌桌");
            }

            if (_handSortButton != null)
            {
                _handSortButton.gameObject.SetActive(liteActive);
            }

            if (_roundStatusText != null) _roundStatusText.gameObject.SetActive(!useV3);
            if (_wallRemainingText != null) _wallRemainingText.gameObject.SetActive(!useV3);
            if (_doraIndicatorsText != null) _doraIndicatorsText.gameObject.SetActive(!useV3);
            if (useV3) HideLegacyOwnHand();

            if (_seatViews != null)
            {
                for (int i = 0; i < _seatViews.Length; i++)
                {
                    if (_seatViews[i]?.Root != null)
                    {
                        _seatViews[i].Root!.SetActive(!useV3);
                    }
                }
            }

            if (_v3OriginalGeometryCaptured)
            {
                if (useV3)
                {
                    SetAnchoredRect(_sessionInfoText?.rectTransform, new Vector2(0f, 1f), new Vector2(0f, 1f), new Vector2(108f, -16f), new Vector2(200f, 22f));
                    ConfigureBannerTypography(_sessionInfoText, compact: true, 9f, 14f);
                    // Upper-left open felt space (below TopWall/TopMeld, right of LeftWall, left of TopRiver).
                    SetRect(_doraIndicatorsText?.rectTransform, new Vector2(-285f, 254f), new Vector2(220f, 22f));
                    SetRect(_statusBannerText?.rectTransform, new Vector2(-285f, 226f), new Vector2(220f, 24f));
                    SetRect(_animationBannerText?.rectTransform, new Vector2(-285f, 198f), new Vector2(220f, 24f));
                    ConfigureBannerTypography(_doraIndicatorsText, compact: true);
                    ConfigureBannerTypography(_statusBannerText, compact: true);
                    ConfigureBannerTypography(_animationBannerText, compact: true);
                    // Upper-right open felt space (right of TopRiver, left of RightMeld, above RightRiver).
                    SetRect(_turnCountdownText?.rectTransform, new Vector2(225f, 240f), new Vector2(220f, 24f));
                    SetRect(_lastDiscardText?.rectTransform, new Vector2(225f, 212f), new Vector2(220f, 22f));
                    ConfigureBannerTypography(_turnCountdownText, compact: true, 10f, 15f);
                    ConfigureBannerTypography(_lastDiscardText, compact: true);
                    // Far upper-right corner (right of RightMeld, above RightWall) across all aspect ratios.
                    SetAnchoredRect(_controlStatusText?.rectTransform, new Vector2(1f, 1f), new Vector2(1f, 1f), new Vector2(-68f, -24f), new Vector2(112f, 22f));
                    SetAnchoredRect(_releaseControlButton != null ? _releaseControlButton.GetComponent<RectTransform>() : null, new Vector2(1f, 1f), new Vector2(1f, 1f), new Vector2(-68f, -58f), new Vector2(112f, 32f));
                    SetAnchoredRect(_claimControlButton != null ? _claimControlButton.GetComponent<RectTransform>() : null, new Vector2(1f, 1f), new Vector2(1f, 1f), new Vector2(-68f, -96f), new Vector2(112f, 32f));
                    SetAnchoredRect(_viewSettlementButton != null ? _viewSettlementButton.GetComponent<RectTransform>() : null, new Vector2(1f, 1f), new Vector2(1f, 1f), new Vector2(-68f, -134f), new Vector2(112f, 32f));
                    SetCompactButtonTypography(_viewSettlementButton, true);
                    ConfigureSkillDock(true);
                    ConfigureV3TileMarkDialogChrome(active: true);
                    ConfigureV3SleeveBloomDialogChrome(active: true);
                    SetRect(_actionPanelRoot != null ? _actionPanelRoot.GetComponent<RectTransform>() : null, new Vector2(0f, -152f), _origActionPanelSize);
                    Image? v3PanelImg = _actionPanelRoot != null ? _actionPanelRoot.GetComponent<Image>() : null;
                    if (v3PanelImg != null)
                    {
                        v3PanelImg.raycastTarget = false;
                        v3PanelImg.color = new Color(0f, 0f, 0f, 0f);
                    }
                    ReflowV3ActionButtons();
                    ApplyV3ActionButtonStyles();
                    if (_candidateSelectionPanel != null && _candidateSelectionPanel.activeSelf)
                    {
                        ConfigureV3CandidatePanelChrome(active: true);
                    }
                    SetRect(_handSortButton != null ? _handSortButton.GetComponent<RectTransform>() : null, new Vector2(-576f, -324f), new Vector2(104f, 38f));
                    if (_canvasBackgroundImage != null) _canvasBackgroundImage.color = new Color32(10, 22, 34, 255);
                }
                else
                {
                    SetAnchoredRect(_sessionInfoText?.rectTransform, new Vector2(_origSessionAnchors.x, _origSessionAnchors.y), new Vector2(_origSessionAnchors.z, _origSessionAnchors.w), _origSessionPos, _origSessionSize);
                    ConfigureBannerTypography(_sessionInfoText, compact: false);
                    SetRect(_doraIndicatorsText?.rectTransform, _origDoraPos, _origDoraSize);
                    ConfigureBannerTypography(_doraIndicatorsText, compact: false);
                    SetRect(_statusBannerText?.rectTransform, _origStatusBannerPos, _origStatusBannerSize);
                    SetRect(_animationBannerText?.rectTransform, _origAnimationBannerPos, _origAnimationBannerSize);
                    ConfigureBannerTypography(_statusBannerText, compact: false);
                    ConfigureBannerTypography(_animationBannerText, compact: false);
                    SetRect(_turnCountdownText?.rectTransform, _origCountdownPos, _origCountdownSize);
                    SetRect(_lastDiscardText?.rectTransform, _origLastDiscardPos, _origLastDiscardSize);
                    ConfigureBannerTypography(_turnCountdownText, compact: false);
                    ConfigureBannerTypography(_lastDiscardText, compact: false);
                    SetAnchoredRect(_controlStatusText?.rectTransform, new Vector2(_origControlStatusAnchors.x, _origControlStatusAnchors.y), new Vector2(_origControlStatusAnchors.z, _origControlStatusAnchors.w), _origControlStatusPos, _origControlStatusSize);
                    SetAnchoredRect(_releaseControlButton != null ? _releaseControlButton.GetComponent<RectTransform>() : null, new Vector2(_origReleaseControlAnchors.x, _origReleaseControlAnchors.y), new Vector2(_origReleaseControlAnchors.z, _origReleaseControlAnchors.w), _origReleaseControlPos, _origReleaseControlSize);
                    SetAnchoredRect(_claimControlButton != null ? _claimControlButton.GetComponent<RectTransform>() : null, new Vector2(_origClaimControlAnchors.x, _origClaimControlAnchors.y), new Vector2(_origClaimControlAnchors.z, _origClaimControlAnchors.w), _origClaimControlPos, _origClaimControlSize);
                    SetAnchoredRect(_viewSettlementButton != null ? _viewSettlementButton.GetComponent<RectTransform>() : null, new Vector2(_origViewSettlementAnchors.x, _origViewSettlementAnchors.y), new Vector2(_origViewSettlementAnchors.z, _origViewSettlementAnchors.w), _origViewSettlementPos, _origViewSettlementSize);
                    SetCompactButtonTypography(_viewSettlementButton, false);
                    ConfigureSkillDock(false);
                    SetRect(_cheatPanelRoot != null ? _cheatPanelRoot.GetComponent<RectTransform>() : null, _origCheatPanelPos, _origCheatPanelSize);
                    SetRect(_cheatPointsText?.rectTransform, _origCheatPointsPos, _origCheatPointsSize);
                    SetRect(_tileMarkButton != null ? _tileMarkButton.GetComponent<RectTransform>() : null, _origTileMarkPos, _origTileMarkSize);
                    SetRect(_sleeveBloomButton != null ? _sleeveBloomButton.GetComponent<RectTransform>() : null, _origSleeveBloomPos, _origSleeveBloomSize);
                    SetRect(_beamSwapButton != null ? _beamSwapButton.GetComponent<RectTransform>() : null, _origBeamSwapPos, _origBeamSwapSize);
                    SetCompactButtonTypography(_tileMarkButton, false);
                    SetCompactButtonTypography(_sleeveBloomButton, false);
                    SetCompactButtonTypography(_beamSwapButton, false);
                    ConfigureV3TileMarkDialogChrome(active: false);
                    ConfigureV3SleeveBloomDialogChrome(active: false);
                    SetRect(_actionPanelRoot != null ? _actionPanelRoot.GetComponent<RectTransform>() : null, _origActionPanelPos, _origActionPanelSize);
                    Image? origPanelImg = _actionPanelRoot != null ? _actionPanelRoot.GetComponent<Image>() : null;
                    if (origPanelImg != null)
                    {
                        origPanelImg.raycastTarget = _origActionPanelRaycastTarget;
                        if (_origActionPanelColorCaptured) origPanelImg.color = _origActionPanelColor;
                    }
                    for (int i = 0; i < _origActionButtonRects.Count; i++)
                    {
                        var item = _origActionButtonRects[i];
                        V3CommandPlate.Restore(item.Btn);
                        SetRect(item.Btn != null ? item.Btn.GetComponent<RectTransform>() : null, item.Pos, item.Size);
                    }
                    for (int i = 0; i < _origActionButtonColors.Count; i++)
                    {
                        var item = _origActionButtonColors[i];
                        Image? bImg = item.Btn != null ? item.Btn.GetComponent<Image>() : null;
                        if (bImg != null) bImg.color = item.Color;
                    }
                    ConfigureV3CandidatePanelChrome(active: false);
                    if (_v3CandidatePrevButton != null) _v3CandidatePrevButton.gameObject.SetActive(false);
                    if (_v3CandidateNextButton != null) _v3CandidateNextButton.gameObject.SetActive(false);
                    if (_specialActionButton != null) _specialActionButton.gameObject.SetActive(false);
                    for (int i = 0; i < _origCandidateButtonRects.Count; i++)
                    {
                        var item = _origCandidateButtonRects[i];
                        if (item.Btn == null) continue;
                        SetRect(item.Btn.GetComponent<RectTransform>(), item.Pos, item.Size);
                        Image? cbImg = item.Btn.GetComponent<Image>();
                        if (cbImg != null) cbImg.color = item.Color;
                        HideV3CandidateOptionVisuals(item.Btn);
                    }
                    if (_candidateOptionTexts != null)
                    {
                        for (int i = 0; i < _candidateOptionTexts.Length; i++)
                        {
                            if (_candidateOptionTexts[i] != null) _candidateOptionTexts[i].gameObject.SetActive(true);
                        }
                    }
                    if (_cancelCandidateOptionButton != null)
                    {
                        SetRect(_cancelCandidateOptionButton.GetComponent<RectTransform>(), _origCancelCandidatePos, _origCancelCandidateSize);
                        SetActionLabel(_cancelCandidateOptionButton, "取消");
                    }
                    SetRect(_handSortButton != null ? _handSortButton.GetComponent<RectTransform>() : null, _origHandSortPos, _origHandSortSize);
                    if (_canvasBackgroundImage != null) _canvasBackgroundImage.color = _origCanvasBackgroundColor;
                }
            }
        }

        private string FormatV3CheatSummary(PlayerCheatState cheat, PlayerSleeveBloomState? activeSleeve)
        {
            int activeMarks = CountActiveMarkedTiles(cheat.TileMark);
            string basePart = $"出千点  {cheat.CheatPoints}    落汗  {activeMarks}/12";
            if (activeSleeve != null && activeSleeve.HasDeadline && activeSleeve.Countdown != null)
            {
                long remMs = Math.Max(0L, activeSleeve.Countdown.RemainingMilliseconds(_clientClock.MonotonicMilliseconds));
                return $"出千点:{cheat.CheatPoints}  藏花{remMs / 1000f:F1}s";
            }
            if (cheat.ArmedCheatKind == PlayerArmedDrawCheatKind.SleeveBloom)
            {
                return $"{basePart} 已开藏花";
            }
            if (cheat.ArmedCheatKind == PlayerArmedDrawCheatKind.BeamSwap)
            {
                return $"{basePart} 已开启";
            }
            return basePart;
        }

        private static int CountActiveMarkedTiles(PlayerTileMarkState? mark)
        {
            if (mark == null || mark.Groups == null || mark.Groups.Count == 0) return 0;
            var distinct = new HashSet<uint>();
            for (int g = 0; g < mark.Groups.Count; g++)
            {
                var tiles = mark.Groups[g].Tiles;
                if (tiles == null) continue;
                for (int t = 0; t < tiles.Count; t++)
                {
                    distinct.Add(tiles[t].TileId);
                }
            }
            return distinct.Count;
        }

        private string FormatSleeveStatusHeader(PlayerSleeveBloomState sleeve)
        {
            string modePart = $"绝技: {FormatSleeveMode(sleeve.Mode)} ({FormatSleeveDrawKind(sleeve.DrawKind)})";
            if (!IsV3TableActive || !sleeve.HasDeadline || sleeve.Countdown == null)
            {
                return modePart;
            }

            long remMs = Math.Max(0L, sleeve.Countdown.RemainingMilliseconds(_clientClock.MonotonicMilliseconds));
            return $"{modePart} 余 {remMs / 1000f:F1}秒";
        }

        private void ConfigureV3TileMarkDialogChrome(bool active)
        {
            if (_tileMarkDialog == null) return;
            Image? bg = _tileMarkDialog.GetComponent<Image>();
            if (active)
            {
                SetRect(_tileMarkDialog.GetComponent<RectTransform>(), new Vector2(0f, -154f), new Vector2(450f, 92f));
                if (bg != null) bg.color = Color.clear;
                V3CommandPlate.Mount((RectTransform)_tileMarkDialog.transform, PlateKind.Panel);
                Transform? tmTitle = _tileMarkDialog.transform.Find("TMTitle");
                if (tmTitle != null) tmTitle.gameObject.SetActive(false);
                SetRect(_tileMarkStatusText?.rectTransform, new Vector2(0f, 23f), new Vector2(416f, 29f));
                SetRect(_confirmTileMarkButton != null ? _confirmTileMarkButton.GetComponent<RectTransform>() : null, new Vector2(-64f, -15f), new Vector2(135f, 40f));
                SetRect(_cancelTileMarkButton != null ? _cancelTileMarkButton.GetComponent<RectTransform>() : null, new Vector2(65f, -15f), new Vector2(102f, 40f));
                V3CommandPlate.Style(_confirmTileMarkButton, PlateKind.Jade, 17);
                V3CommandPlate.Style(_cancelTileMarkButton, PlateKind.Quiet, 17);
            }
            else if (_v3OriginalGeometryCaptured)
            {
                SetRect(_tileMarkDialog.GetComponent<RectTransform>(), _origTileMarkDialogPos, _origTileMarkDialogSize);
                if (bg != null && _origTileMarkDialogColorCaptured) bg.color = _origTileMarkDialogColor;
                Transform? tmTitle = _tileMarkDialog.transform.Find("TMTitle");
                if (tmTitle != null) tmTitle.gameObject.SetActive(true);
                SetRect(_tileMarkStatusText?.rectTransform, _origTileMarkStatusPos, _origTileMarkStatusSize);
                SetRect(_confirmTileMarkButton != null ? _confirmTileMarkButton.GetComponent<RectTransform>() : null, _origConfirmTileMarkPos, _origConfirmTileMarkSize);
                SetRect(_cancelTileMarkButton != null ? _cancelTileMarkButton.GetComponent<RectTransform>() : null, _origCancelTileMarkPos, _origCancelTileMarkSize);
                _tileMarkDialog.transform.Find("V3CommandPlate")?.gameObject.SetActive(false);
                V3CommandPlate.Restore(_confirmTileMarkButton);
                V3CommandPlate.Restore(_cancelTileMarkButton);
            }
        }

        private void ConfigureV3SleeveBloomDialogChrome(bool active)
        {
            if (_sleeveBloomDialog == null) return;
            Image? bg = _sleeveBloomDialog.GetComponent<Image>();
            if (active)
            {
                SetRect(_sleeveBloomDialog.GetComponent<RectTransform>(), new Vector2(0f, -44f), new Vector2(548f, 248f));
                if (bg != null) bg.color = Color.clear;
                V3CommandPlate.Mount((RectTransform)_sleeveBloomDialog.transform, PlateKind.Panel);
                Transform? slTitle = _sleeveBloomDialog.transform.Find("SLTitle");
                if (slTitle != null)
                {
                    SetRect(slTitle.GetComponent<RectTransform>(), new Vector2(0f, 108f), new Vector2(460f, 24f));
                }
                SetRect(_sleeveBloomStatusText?.rectTransform, new Vector2(0f, 84f), new Vector2(512f, 22f));
                SetRect(_sleeveTileDisplayText?.rectTransform, new Vector2(0f, 60f), new Vector2(512f, 22f));

                bool hasThird = _sleeveThirdButton != null && _sleeveThirdButton.gameObject.activeSelf;
                if (hasThird)
                {
                    SetRect(_sleeveStoreButton != null ? _sleeveStoreButton.GetComponent<RectTransform>() : null, new Vector2(-172f, -42f), new Vector2(146f, 34f));
                    SetRect(_sleeveSwapButton != null ? _sleeveSwapButton.GetComponent<RectTransform>() : null, new Vector2(0f, -42f), new Vector2(146f, 34f));
                    SetRect(_sleeveThirdButton != null ? _sleeveThirdButton.GetComponent<RectTransform>() : null, new Vector2(172f, -42f), new Vector2(146f, 34f));
                }
                else
                {
                    SetRect(_sleeveStoreButton != null ? _sleeveStoreButton.GetComponent<RectTransform>() : null, new Vector2(-96f, -42f), new Vector2(168f, 34f));
                    SetRect(_sleeveSwapButton != null ? _sleeveSwapButton.GetComponent<RectTransform>() : null, new Vector2(96f, -42f), new Vector2(168f, 34f));
                }
                SetRect(_sleevePassButton != null ? _sleevePassButton.GetComponent<RectTransform>() : null, new Vector2(-84f, -88f), new Vector2(132f, 32f));
                SetRect(_cancelSleeveButton != null ? _cancelSleeveButton.GetComponent<RectTransform>() : null, new Vector2(84f, -88f), new Vector2(132f, 32f));
                V3CommandPlate.Style(_sleeveStoreButton, PlateKind.Jade, 14);
                V3CommandPlate.Style(_sleeveSwapButton, PlateKind.Blue, 14);
                V3CommandPlate.Style(_sleeveThirdButton, PlateKind.Amber, 14);
                V3CommandPlate.Style(_sleevePassButton, PlateKind.Quiet, 14);
                V3CommandPlate.Style(_cancelSleeveButton, PlateKind.Quiet, 14);
            }
            else if (_v3OriginalGeometryCaptured)
            {
                SetRect(_sleeveBloomDialog.GetComponent<RectTransform>(), _origSleeveBloomDialogPos, _origSleeveBloomDialogSize);
                if (bg != null && _origSleeveBloomDialogColorCaptured) bg.color = _origSleeveBloomDialogColor;
                Transform? slTitle = _sleeveBloomDialog.transform.Find("SLTitle");
                if (slTitle != null)
                {
                    SetRect(slTitle.GetComponent<RectTransform>(), new Vector2(0f, 70f), new Vector2(400f, 30f));
                }
                SetRect(_sleeveBloomStatusText?.rectTransform, _origSleeveStatusPos, _origSleeveStatusSize);
                SetRect(_sleeveTileDisplayText?.rectTransform, _origSleeveDisplayPos, _origSleeveDisplaySize);
                SetRect(_sleeveStoreButton != null ? _sleeveStoreButton.GetComponent<RectTransform>() : null, _origSleeveStorePos, _origSleeveStoreSize);
                SetRect(_sleeveSwapButton != null ? _sleeveSwapButton.GetComponent<RectTransform>() : null, _origSleeveSwapPos, _origSleeveSwapSize);
                SetRect(_sleevePassButton != null ? _sleevePassButton.GetComponent<RectTransform>() : null, _origSleevePassPos, _origSleevePassSize);
                SetRect(_cancelSleeveButton != null ? _cancelSleeveButton.GetComponent<RectTransform>() : null, _origCancelSleevePos, _origCancelSleeveSize);
                if (_sleeveThirdButton != null && _origSleeveThirdSize.sqrMagnitude > 0.01f)
                {
                    SetRect(_sleeveThirdButton.GetComponent<RectTransform>(), _origSleeveThirdPos, _origSleeveThirdSize);
                }
                _sleeveBloomDialog.transform.Find("V3CommandPlate")?.gameObject.SetActive(false);
                V3CommandPlate.Restore(_sleeveStoreButton);
                V3CommandPlate.Restore(_sleeveSwapButton);
                V3CommandPlate.Restore(_sleeveThirdButton);
                V3CommandPlate.Restore(_sleevePassButton);
                V3CommandPlate.Restore(_cancelSleeveButton);
                for (int i = 0; i < _v3SleevePreviewBg.Length; i++)
                {
                    if (_v3SleevePreviewBg[i] != null) _v3SleevePreviewBg[i]!.gameObject.SetActive(false);
                }
            }
        }

        private void EnsureV3SleevePreviewCards()
        {
            if (_sleeveBloomDialog == null) return;
            TMP_FontAsset? font = _sleeveTileDisplayText != null ? _sleeveTileDisplayText.font : _roundStatusText?.font;
            SleeveBloomChoice[] choices = { SleeveBloomChoice.First, SleeveBloomChoice.Second, SleeveBloomChoice.Third };
            for (int i = 0; i < _v3SleevePreviewBg.Length; i++)
            {
                if (_v3SleevePreviewBg[i] != null) continue;
                SleeveBloomChoice choice = choices[i];
                var cardGo = new GameObject($"V3SleevePreviewCard_{i}", typeof(RectTransform), typeof(Image), typeof(Button), typeof(UiPointerLifecycleTrigger));
                cardGo.transform.SetParent(_sleeveBloomDialog.transform, false);
                var cardRt = (RectTransform)cardGo.transform;
                cardRt.sizeDelta = new Vector2(56f, 64f);
                var cardImg = cardGo.GetComponent<Image>();
                cardImg.color = new Color(0.98f, 0.96f, 0.91f, 1f);
                cardImg.raycastTarget = true;
                var cardBtn = cardGo.GetComponent<Button>();
                cardBtn.targetGraphic = cardImg;
                cardBtn.onClick.AddListener(() => OnSleeveCardClicked(choice));
                _v3SleevePreviewButtons[i] = cardBtn;
                _v3SleevePreviewBg[i] = cardImg;

                var faceGo = new GameObject("Face", typeof(RectTransform), typeof(Image));
                faceGo.transform.SetParent(cardGo.transform, false);
                var faceRt = (RectTransform)faceGo.transform;
                faceRt.anchorMin = new Vector2(0.14f, 0.27f);
                faceRt.anchorMax = new Vector2(0.86f, 0.94f);
                faceRt.offsetMin = Vector2.zero;
                faceRt.offsetMax = Vector2.zero;
                var faceImg = faceGo.GetComponent<Image>();
                faceImg.preserveAspect = true;
                faceImg.raycastTarget = false;
                _v3SleevePreviewFaces[i] = faceImg;

                if (font != null)
                {
                    var badgeGo = new GameObject("Tag");
                    badgeGo.SetActive(false);
                    badgeGo.transform.SetParent(cardGo.transform, false);
                    var bRt = badgeGo.AddComponent<RectTransform>();
                    bRt.anchorMin = new Vector2(0f, 0f);
                    bRt.anchorMax = new Vector2(1f, 0.25f);
                    bRt.offsetMin = Vector2.zero;
                    bRt.offsetMax = Vector2.zero;
                    var bTxt = badgeGo.AddComponent<TextMeshProUGUI>();
                    bTxt.font = font;
                    bTxt.fontSize = 9.5f;
                    bTxt.fontStyle = FontStyles.Bold;
                    bTxt.color = new Color(0.10f, 0.16f, 0.22f, 1f);
                    bTxt.alignment = TextAlignmentOptions.Center;
                    bTxt.raycastTarget = false;
                    badgeGo.SetActive(true);
                    _v3SleevePreviewBadges[i] = bTxt;
                }
                cardGo.SetActive(false);
            }
        }

        private void UpdateV3SleevePreviewCards(PlayerSleeveBloomState sleeve)
        {
            EnsureV3SleevePreviewCards();
            PlayerTableIdentity? identity = _latestView?.Identity;
            string revealKey = identity == null ? string.Empty : string.Join("|", identity.Generation, identity.SessionId, identity.RoomId,
                identity.RoundId, identity.Seat, identity.ConnectionEpoch, identity.OwnerEpoch, identity.BindingEpoch,
                _latestView?.Own?.Control?.ControlEpoch, sleeve.OfferId, sleeve.CreatedTurnNumber);
            if (!string.Equals(_sleeveRevealKey, revealKey, StringComparison.Ordinal))
            {
                _sleeveRevealKey = revealKey;
                _sleeveRevealStart = _allowSleeveReveal && _v3TableView?.MotionMode == V3MotionMode.Normal && !AnimationsSuspended
                    ? Time.realtimeSinceStartup : -1f;
            }
            bool hasThird = sleeve.ThirdTileId.HasValue;
            bool canOperate = CanOperateSleeveOffer(sleeve);
            uint?[] ids = { sleeve.FirstTileId, sleeve.SecondTileId, sleeve.ThirdTileId };
            string[] tags =
            {
                sleeve.FirstCanTsumo ? "自摸" : sleeve.FirstCanClosedKan ? "暗杠" : FormatSleeveSourceLabel(sleeve, 0),
                sleeve.SecondCanTsumo ? "自摸" : sleeve.SecondCanClosedKan ? "暗杠" : FormatSleeveSourceLabel(sleeve, 1),
                sleeve.ThirdCanTsumo ? "自摸" : sleeve.ThirdCanClosedKan ? "暗杠" : FormatSleeveSourceLabel(sleeve, 2)
            };

            for (int i = 0; i < _v3SleevePreviewBg.Length; i++)
            {
                Image? card = _v3SleevePreviewBg[i];
                Button? btn = _v3SleevePreviewButtons[i];
                if (card == null) continue;
                uint? id = ids[i];
                if (!id.HasValue)
                {
                    if (btn != null) btn.interactable = false;
                    card.gameObject.SetActive(false);
                    continue;
                }

                float x = hasThird ? (-148f + i * 148f) : (i == 0 ? -96f : 96f);
                SetRect(card.rectTransform, new Vector2(x, 16f), new Vector2(56f, 64f));
                card.gameObject.SetActive(true);
                card.transform.localScale = _sleeveRevealStart >= 0f ? Vector3.one * .65f : Vector3.one;
                card.color = canOperate
                    ? new Color(0.98f, 0.96f, 0.91f, 1f)
                    : new Color(0.70f, 0.72f, 0.74f, 0.85f);
                if (btn != null) btn.interactable = canOperate;

                Image? faceImg = _v3SleevePreviewFaces[i];
                if (faceImg != null)
                {
                    Sprite? sp = TileFaceSprites.Get(id.Value);
                    faceImg.sprite = sp;
                    faceImg.enabled = sp != null;
                }
                TextMeshProUGUI? badge = _v3SleevePreviewBadges[i];
                if (badge != null)
                {
                    badge.text = tags[i];
                }
            }
        }

        private void UpdateSleeveReveal()
        {
            if (_sleeveRevealStart < 0f) return;
            if (_sleeveBloomDialog == null || !_sleeveBloomDialog.activeInHierarchy || AnimationsSuspended ||
                _v3TableView?.MotionMode != V3MotionMode.Normal || _latestView?.Identity.IsPrivateAuthorized != true ||
                _latestView.Own?.Control == null || _latestView.Own.Control.ControlledByComputer)
            { _sleeveRevealStart = -1f; }
            float t = _sleeveRevealStart < 0f ? 1f : Mathf.Clamp01((Time.realtimeSinceStartup - _sleeveRevealStart) / .13f);
            float scale = .65f + .35f * (t * t * (3f - 2f * t));
            foreach (Button? button in _v3SleevePreviewButtons)
                if (button != null) button.transform.localScale = Vector3.one * scale;
            if (t >= 1f) _sleeveRevealStart = -1f;
        }

        private static void ConfigureBannerTypography(TextMeshProUGUI? label, bool compact, float minSize = 11f, float maxSize = 16f)
        {
            if (label == null) return;
            label.enableAutoSizing = compact;
            if (compact)
            {
                label.fontSizeMin = minSize;
                label.fontSizeMax = maxSize;
                // Truncate avoids TMP missing-glyph warning spam when NotoSansSC-Regular SDF lacks U+2026 Ellipsis.
                label.overflowMode = TextOverflowModes.Truncate;
            }
        }

        private void ResolveOwnTileEdgeColors(out Color backYellow, out Color frontWhite)
        {
            V3Appearance? skin = _v3Resources?.DefaultAppearance;
            Color back = skin?.backPalette != null && skin.backPalette.Length > 0
                ? skin.backPalette[Mathf.Clamp(skin.back, 0, skin.backPalette.Length - 1)]
                : new Color(0.894f, 0.604f, 0.196f, 1f);
            Color edge = skin?.edgePalette != null && skin.edgePalette.Length > 0
                ? skin.edgePalette[Mathf.Clamp(skin.edge, 0, skin.edgePalette.Length - 1)]
                : new Color(0.729f, 0.667f, 0.569f, 1f);
            backYellow = back;
            frontWhite = Color.Lerp(edge, Color.white, 0.86f);
        }

        private static void SetCompactButtonTypography(Button? button, bool compact)
        {
            if (button == null) return;
            var label = button.GetComponentInChildren<TMP_Text>(true);
            if (label == null) return;
            label.enableAutoSizing = compact;
            if (compact)
            {
                label.fontSizeMin = 8f;
                label.fontSizeMax = 12f;
            }
        }

        private static void SetRect(RectTransform? rt, Vector2 pos, Vector2 size)
        {
            if (rt == null) return;
            rt.anchoredPosition = pos;
            rt.sizeDelta = size;
        }

        private static void CaptureRectAndAnchors(RectTransform? rt, out Vector2 pos, out Vector2 size, out Vector4 anchors)
        {
            CaptureRect(rt, out pos, out size);
            anchors = rt != null
                ? new Vector4(rt.anchorMin.x, rt.anchorMin.y, rt.anchorMax.x, rt.anchorMax.y)
                : new Vector4(0.5f, 0.5f, 0.5f, 0.5f);
        }

        private static void SetAnchoredRect(RectTransform? rt, Vector2 anchorMin, Vector2 anchorMax, Vector2 pos, Vector2 size)
        {
            if (rt == null) return;
            rt.anchorMin = anchorMin;
            rt.anchorMax = anchorMax;
            rt.anchoredPosition = pos;
            rt.sizeDelta = size;
        }
    }

    /// <summary>
    /// Presentation model and controls for a single seat on the Mahjong table (0..3).
    /// </summary>
    [Serializable]
    public sealed class TableSeatView
    {
        [SerializeField] private GameObject? _root;
        [SerializeField] private TextMeshProUGUI? _seatNameText;
        [SerializeField] private TextMeshProUGUI? _scoreText;
        [SerializeField] private TextMeshProUGUI? _handText;
        [SerializeField] private GameObject? _riichiBadge;
        [SerializeField] private TextMeshProUGUI? _discardsText;
        [SerializeField] private TextMeshProUGUI? _meldsText;
        [SerializeField] private TextMeshProUGUI? _ankanText;
        private GameObject? _riverImagesRoot;
        private readonly List<Image> _riverTileImages = new List<Image>();

        public GameObject? Root => _root;
        public TextMeshProUGUI? SeatNameText => _seatNameText;
        public TextMeshProUGUI? ScoreText => _scoreText;
        public TextMeshProUGUI? HandText => _handText;
        public GameObject? RiichiBadge => _riichiBadge;
        public TextMeshProUGUI? DiscardsText => _discardsText;
        public TextMeshProUGUI? MeldsText => _meldsText;
        public TextMeshProUGUI? AnkanText => _ankanText;

        public void BindControls(
            GameObject? root,
            TextMeshProUGUI? seatNameText,
            TextMeshProUGUI? scoreText,
            TextMeshProUGUI? handText,
            GameObject? riichiBadge,
            TextMeshProUGUI? discardsText,
            TextMeshProUGUI? meldsText,
            TextMeshProUGUI? ankanText)
        {
            _root = root;
            _seatNameText = seatNameText;
            _scoreText = scoreText;
            _handText = handText;
            _riichiBadge = riichiBadge;
            _discardsText = discardsText;
            _meldsText = meldsText;
            _ankanText = ankanText;
            _riverImagesRoot = null;
            _riverTileImages.Clear();
        }

        public void Clear()
        {
            if (_seatNameText != null) _seatNameText.text = string.Empty;
            if (_scoreText != null) _scoreText.text = string.Empty;
            if (_handText != null) _handText.text = string.Empty;
            if (_riichiBadge != null) _riichiBadge.SetActive(false);
            if (_discardsText != null) _discardsText.text = string.Empty;
            if (_meldsText != null) _meldsText.text = string.Empty;
            if (_ankanText != null) _ankanText.text = string.Empty;
            if (_riverImagesRoot != null) _riverImagesRoot.SetActive(false);
        }

        public void RenderSeat(PlayerSeatState seat, PlayerTableViewState view, bool isOwnSeat)
        {
            // Dynamically calculate seat wind based on confirmed dealer seat
            int relativeWind = (seat.Seat - (int)view.Board.DealerSeat + 4) % 4;
            string seatLabel = $"{TileTextHelper.FormatWind(relativeWind)}家";
            bool isCurrentTurn = view.Board.CurrentSeat == seat.Seat;
            bool isDealer = view.Board.DealerSeat == seat.Seat;
            long scorePoints = 0;
            for (int i = 0; i < view.Board.Scores.Count; i++)
            {
                if (view.Board.Scores[i].Seat == seat.Seat)
                {
                    scorePoints = view.Board.Scores[i].Score;
                    break;
                }
            }

            if (isOwnSeat && view.Own != null)
            {
                UpdateOwnSeat(seat, view.Own, seatLabel, isCurrentTurn, isDealer, scorePoints);
            }
            else
            {
                UpdateOpponentSeat(seat, seatLabel, isCurrentTurn, isDealer, scorePoints);
            }
            if (LocalLiteRunContext.Enabled && RenderRiverImages(seat))
            {
                if (_discardsText != null) _discardsText.text = string.Empty;
            }
        }

        private bool RenderRiverImages(PlayerSeatState seat)
        {
            if (_root == null) return false;
            bool side = seat.Seat == 1 || seat.Seat == 3;
            int columns = side ? 4 : 9;
            float width = side ? 25f : 30f;
            float height = side ? 33f : 40f;
            float gap = 2f;
            Vector2 size = side ? new Vector2(108f, 208f) : new Vector2(286f, 126f);
            Vector2 offset = seat.Seat switch
            {
                0 => new Vector2(0f, 105f),
                1 => new Vector2(-225f, 0f),
                2 => new Vector2(0f, -105f),
                _ => new Vector2(225f, 0f)
            };
            if (_riverImagesRoot == null)
            {
                _riverImagesRoot = new GameObject("SeatRiverImages", typeof(RectTransform));
                _riverImagesRoot.transform.SetParent(_root.transform, false);
            }
            RectTransform rootRect = (RectTransform)_riverImagesRoot.transform;
            rootRect.anchorMin = rootRect.anchorMax = new Vector2(0.5f, 0.5f);
            rootRect.pivot = new Vector2(0.5f, 0.5f);
            rootRect.anchoredPosition = offset;
            rootRect.sizeDelta = size;
            IReadOnlyList<PlayerDiscardState> discards = seat.Discards;
            for (int i = 0; i < discards.Count; i++)
            {
                Sprite? sprite = TileFaceSprites.Get(discards[i].TileId);
                if (sprite == null)
                {
                    _riverImagesRoot.SetActive(false);
                    return false;
                }
                if (i >= _riverTileImages.Count)
                {
                    var tile = new GameObject("RiverTile_" + i, typeof(RectTransform), typeof(Image));
                    tile.transform.SetParent(rootRect, false);
                    _riverTileImages.Add(tile.GetComponent<Image>());
                }
                Image image = _riverTileImages[i];
                image.sprite = sprite;
                image.preserveAspect = true;
                image.raycastTarget = false;
                image.color = discards[i].RiichiDiscard
                    ? new Color(1f, 0.89f, 0.42f)
                    : discards[i].Tsumogiri ? new Color(0.83f, 0.86f, 0.9f) : Color.white;
                RectTransform tileRect = (RectTransform)image.transform;
                tileRect.anchorMin = tileRect.anchorMax = new Vector2(0f, 1f);
                tileRect.pivot = new Vector2(0f, 1f);
                tileRect.sizeDelta = new Vector2(width, height);
                tileRect.anchoredPosition = new Vector2(
                    (i % columns) * (width + gap), -(i / columns) * (height + gap));
                image.gameObject.SetActive(true);
            }
            for (int i = discards.Count; i < _riverTileImages.Count; i++)
                _riverTileImages[i].gameObject.SetActive(false);
            _riverImagesRoot.SetActive(discards.Count > 0);
            return true;
        }

        public void UpdateOpponentSeat(
            PlayerSeatState seat,
            string seatLabel,
            bool isCurrentTurn,
            bool isDealer = false,
            long score = 25000)
        {
            if (_seatNameText != null)
            {
                string dealer = isDealer ? " [庄]" : "";
                string turn = isCurrentTurn ? " >" : "";
                _seatNameText.text = $"{seatLabel}{dealer}{turn}";
            }

            if (_scoreText != null)
            {
                _scoreText.text = $"{score}点";
            }

            if (_handText != null)
            {
                if (seat.HandCount.HasValue)
                {
                    uint count = seat.HandCount.Value;
                    var sb = new StringBuilder();
                    sb.Append($"手牌: {count}张 ");
                    for (int i = 0; i < count && i < 14; i++)
                    {
                        sb.Append("[牌]");
                    }
                    _handText.text = sb.ToString();
                }
                else
                {
                    _handText.text = "手牌: ?张";
                }
            }

            if (_riichiBadge != null)
            {
                _riichiBadge.SetActive(seat.Riichi);
            }

            if (_discardsText != null)
            {
                _discardsText.text = FormatDiscards(seat.Discards);
            }

            if (_meldsText != null)
            {
                _meldsText.text = FormatMelds(seat.Melds, isOwnSeat: false);
            }

            if (_ankanText != null)
            {
                int ankanCount = 0;
                for (int i = 0; i < seat.Melds.Count; i++)
                {
                    if (seat.Melds[i].IsConcealedKan)
                    {
                        ankanCount++;
                    }
                }

                if (ankanCount > 0)
                {
                    _ankanText.text = $"暗杠: {ankanCount}组";
                }
                else
                {
                    _ankanText.text = string.Empty;
                }
            }
        }

        public void UpdateOwnSeat(
            PlayerSeatState seat,
            PlayerOwnState own,
            string seatLabel,
            bool isCurrentTurn,
            bool isDealer,
            long score)
        {
            if (_seatNameText != null)
            {
                string dealer = isDealer ? " [庄]" : "";
                string turn = isCurrentTurn ? " ◀" : "";
                string furiten = own.Furiten ? " [振听]" : "";
                _seatNameText.text = $"{seatLabel} (自家){dealer}{turn}{furiten}";
            }

            if (_scoreText != null)
            {
                _scoreText.text = $"{score}点";
            }

            if (_handText != null)
            {
                var sb = new StringBuilder();
                sb.Append($"手牌: {own.ClosedTiles.Count}张");
                if (own.DrawnTileId.HasValue)
                {
                    sb.Append($" 摸牌:[{TileTextHelper.FormatTile(own.DrawnTileId.Value)}]");
                }
                _handText.text = sb.ToString();
            }

            if (_riichiBadge != null)
            {
                _riichiBadge.SetActive(seat.Riichi);
            }

            if (_discardsText != null)
            {
                _discardsText.text = FormatDiscards(seat.Discards);
            }

            if (_meldsText != null)
            {
                _meldsText.text = FormatMelds(seat.Melds, isOwnSeat: true);
            }

            if (_ankanText != null)
            {
                _ankanText.text = string.Empty;
            }
        }

        private static string FormatDiscards(IReadOnlyList<PlayerDiscardState> discards)
        {
            if (discards == null || discards.Count == 0) return "牌河: 无";
            var sb = new StringBuilder("牌河: ");
            for (int i = 0; i < discards.Count; i++)
            {
                var d = discards[i];
                string r = d.RiichiDiscard ? "[立]" : "";
                string t = d.Tsumogiri ? "'" : "";
                sb.Append($"{TileTextHelper.FormatTile(d.TileId)}{r}{t} ");
            }
            return sb.ToString().TrimEnd();
        }

        private static string FormatMelds(IReadOnlyList<PlayerMeldState> melds, bool isOwnSeat)
        {
            if (melds == null || melds.Count == 0) return "副露: 门清";
            var sb = new StringBuilder("副露: ");
            for (int i = 0; i < melds.Count; i++)
            {
                var m = melds[i];
                if (m.IsPlaceholder)
                {
                    sb.Append("[暗杠:4张] ");
                    continue;
                }
                string kind = TileTextHelper.FormatMeldKind(m.Kind);
                var tiles = new StringBuilder();
                for (int t = 0; t < m.TileIds.Count; t++)
                {
                    if (t > 0) tiles.Append(',');
                    tiles.Append(TileTextHelper.FormatTile(m.TileIds[t]));
                }
                sb.Append($"[{kind}:{tiles}] ");
            }
            return sb.ToString().TrimEnd();
        }
    }

    internal static class TileFaceSprites
    {
        private static readonly Dictionary<string, Sprite> Cache = new Dictionary<string, Sprite>(StringComparer.Ordinal);

        internal static string? ResourceName(uint tileId) => TileFaceMapper.ToResourceName(tileId);

        internal static Sprite? Get(uint tileId)
        {
            string? name = ResourceName(tileId);
            if (name == null) return null;
            if (Cache.TryGetValue(name, out Sprite cached)) return cached;
            Sprite? sprite = Resources.Load<Sprite>("TileFaces/" + name);
            if (sprite == null) return null;
            Cache.Add(name, sprite);
            return sprite;
        }

        internal static bool Render(
            Transform parent,
            uint tileId,
            bool highlighted = false,
            bool acceptsPointer = false,
            bool renderV3StandingCap = false,
            Color? v3BackColor = null,
            Color? v3FrontColor = null)
        {
            Sprite? sprite = Get(tileId);
            if (sprite == null) return false;
            Transform? existing = parent.Find("TileFaceImage");
            GameObject face = existing != null ? existing.gameObject :
                new GameObject("TileFaceImage", typeof(RectTransform), typeof(Image));
            if (existing == null) face.transform.SetParent(parent, false);
            RectTransform rect = (RectTransform)face.transform;
            rect.anchorMin = Vector2.zero;
            rect.anchorMax = Vector2.one;
            rect.offsetMin = new Vector2(3f, 3f);
            rect.offsetMax = new Vector2(-3f, -3f);
            Image image = face.GetComponent<Image>();
            image.sprite = sprite;
            image.preserveAspect = true;
            // The hand's text graphic stops receiving hits when its text is cleared.
            // Its face forwards pointer events to the Button on the parent.
            image.raycastTarget = acceptsPointer;
            image.color = highlighted ? new Color(1f, 0.92f, 0.38f) : Color.white;
            face.SetActive(true);
            face.transform.SetAsLastSibling();

            if (renderV3StandingCap)
            {
                Color back = v3BackColor ?? new Color(0.894f, 0.604f, 0.196f, 1f);
                Color front = v3FrontColor ?? Color.Lerp(new Color(0.729f, 0.667f, 0.569f, 1f), Color.white, 0.86f);
                RenderTopEdgeStrip(parent, "V3TileTopBackEdge", 0.87f, 0.97f, back);
                RenderTopEdgeStrip(parent, "V3TileTopFrontEdge", 0.75f, 0.87f, front);
            }
            else
            {
                HideEdgeStrip(parent, "V3TileTopBackEdge");
                HideEdgeStrip(parent, "V3TileTopFrontEdge");
            }
            return true;
        }

        private static void RenderTopEdgeStrip(Transform parent, string name, float anchorYMin, float anchorYMax, Color color)
        {
            Transform? existing = parent.Find(name);
            GameObject strip = existing != null ? existing.gameObject :
                new GameObject(name, typeof(RectTransform), typeof(Image));
            if (existing == null) strip.transform.SetParent(parent, false);
            RectTransform rect = (RectTransform)strip.transform;
            rect.anchorMin = new Vector2(0.05f, anchorYMin);
            rect.anchorMax = new Vector2(0.95f, anchorYMax);
            rect.offsetMin = Vector2.zero;
            rect.offsetMax = Vector2.zero;
            Image image = strip.GetComponent<Image>();
            image.color = color;
            image.raycastTarget = false;
            strip.SetActive(true);
            strip.transform.SetAsLastSibling();
        }

        private static void HideEdgeStrip(Transform parent, string name)
        {
            Transform? strip = parent.Find(name);
            if (strip != null) strip.gameObject.SetActive(false);
        }

        internal static void Hide(Transform parent)
        {
            Transform? face = parent.Find("TileFaceImage");
            if (face != null) face.gameObject.SetActive(false);
            HideEdgeStrip(parent, "V3TileTopBackEdge");
            HideEdgeStrip(parent, "V3TileTopFrontEdge");
        }
    }

    /// <summary>
    /// Helper for formatting Japanese Riichi Mahjong tiles and seat names to player-facing Chinese.
    /// Distinguishes aka-dora (red fives 19, 55, 91).
    /// </summary>
    public static class TileTextHelper
    {
        private static readonly string[] Man = { "1万", "2万", "3万", "4万", "5万", "6万", "7万", "8万", "9万" };
        private static readonly string[] Sou = { "1索", "2索", "3索", "4索", "5索", "6索", "7索", "8索", "9索" };
        private static readonly string[] Pin = { "1筒", "2筒", "3筒", "4筒", "5筒", "6筒", "7筒", "8筒", "9筒" };
        private static readonly string[] Honors = { "东", "南", "西", "北", "白", "发", "中" };

        public static string FormatTile(uint tileId)
        {
            if (tileId > 135) return $"?[{tileId}]";

            // Distinguish aka-dora (red fives)
            if (tileId == 19) return "赤5万";
            if (tileId == 55) return "赤5索";
            if (tileId == 91) return "赤5筒";

            int kind = (int)(tileId / 4);
            if (kind < 9) return Man[kind];
            if (kind < 18) return Sou[kind - 9];
            if (kind < 27) return Pin[kind - 18];
            if (kind < 34) return Honors[kind - 27];

            return $"?[{tileId}]";
        }

        public static string FormatTileList(IReadOnlyList<uint>? tiles)
        {
            if (tiles == null || tiles.Count == 0) return "无";
            var sb = new StringBuilder();
            for (int i = 0; i < tiles.Count; i++)
            {
                if (i > 0) sb.Append(' ');
                sb.Append(FormatTile(tiles[i]));
            }
            return sb.ToString();
        }

        public static string FormatMarkedTile(uint tileId, int remainingRounds)
        {
            return $"★{FormatTile(tileId)}(余{remainingRounds}局)";
        }

        public static bool IsTileMarked(PlayerTileMarkState? markState, uint tileId)
        {
            if (markState == null || markState.Groups == null) return false;
            for (int g = 0; g < markState.Groups.Count; g++)
            {
                var group = markState.Groups[g];
                if (group.Tiles == null) continue;
                for (int t = 0; t < group.Tiles.Count; t++)
                {
                    if (group.Tiles[t].TileId == tileId &&
                        !string.Equals(group.Tiles[t].Area, "NOT_VISIBLE", StringComparison.Ordinal))
                    {
                        return true;
                    }
                }
            }
            return false;
        }

        public static bool IsOwnHandMarked(PlayerTileMarkState? markState, uint tileId, int viewerSeat)
        {
            if (markState == null || markState.Groups == null) return false;
            for (int g = 0; g < markState.Groups.Count; g++)
            {
                var group = markState.Groups[g];
                if (group.Tiles == null) continue;
                for (int t = 0; t < group.Tiles.Count; t++)
                {
                    var markedTile = group.Tiles[t];
                    if (markedTile.TileId != tileId) continue;
                    string area = markedTile.Area ?? string.Empty;
                    if (string.Equals(area, "NOT_VISIBLE", StringComparison.Ordinal)) continue;
                    if (area.Length == 0) return true;
                    if (string.Equals(area, "OWN_HAND", StringComparison.Ordinal) &&
                        (viewerSeat < 0 || markedTile.Seat < 0 || markedTile.Seat == viewerSeat))
                    {
                        return true;
                    }
                }
            }
            return false;
        }

        public static string FormatWind(int wind)
        {
            return wind switch
            {
                0 => "东",
                1 => "南",
                2 => "西",
                3 => "北",
                _ => "东"
            };
        }

        public static string FormatSeatName(int seat)
        {
            return seat switch
            {
                0 => "东家 (起庄)",
                1 => "南家",
                2 => "西家",
                3 => "北家",
                _ => $"席位{seat}"
            };
        }

        public static string FormatMeldKind(PlayerMeldKind kind)
        {
            return kind switch
            {
                PlayerMeldKind.Chi => "吃",
                PlayerMeldKind.Pon => "碰",
                PlayerMeldKind.OpenKan => "大明杠",
                PlayerMeldKind.ClosedKan => "暗杠",
                PlayerMeldKind.AddedKan => "加杠",
                _ => "未知副露"
            };
        }

        public static string FormatCandidateActionKind(PlayerLegalActionState action)
        {
            if (action.Action == PlayerActionKind.DeclareKan && !string.IsNullOrEmpty(action.OptionId))
            {
                if (action.OptionId.StartsWith("closed-kan-", StringComparison.Ordinal)) return "暗杠";
                if (action.OptionId.StartsWith("added-kan-", StringComparison.Ordinal)) return "加杠";
                if (action.OptionId.StartsWith("open-kan-", StringComparison.Ordinal)) return "大明杠";
            }
            return FormatActionKind(action.Action);
        }

        public static string FormatActionKind(PlayerActionKind kind)
        {
            return kind switch
            {
                PlayerActionKind.DiscardTile => "打牌",
                PlayerActionKind.DeclareChi => "吃",
                PlayerActionKind.DeclarePon => "碰",
                PlayerActionKind.DeclareKan => "杠",
                PlayerActionKind.DeclareRiichi => "立直",
                PlayerActionKind.DeclareTsumo => "自摸",
                PlayerActionKind.DeclareRon => "荣和",
                PlayerActionKind.Pass => "跳过",
                PlayerActionKind.DeclareAbortiveDraw => "流局申请",
                PlayerActionKind.DeclareAgariYame => "和了终局",
                _ => "操作"
            };
        }

        public static string FormatBeamSwapSlotKind(PlayerBeamSwapSlotKind slotKind, uint slotIndex)
        {
            return slotKind switch
            {
                PlayerBeamSwapSlotKind.Wall => $"牌山 槽位{slotIndex}",
                PlayerBeamSwapSlotKind.DeadWall => $"王牌死山 槽位{slotIndex}",
                PlayerBeamSwapSlotKind.Replacement => $"岭上牌 槽位{slotIndex}",
                _ => $"槽位{slotIndex}"
            };
        }
    }
}
