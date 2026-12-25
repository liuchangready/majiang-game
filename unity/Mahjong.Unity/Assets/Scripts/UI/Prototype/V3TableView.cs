#nullable enable
using System;
using System.Collections.Generic;
using TMPro;
using UnityEngine;
using UnityEngine.EventSystems;
using UnityEngine.UI;

namespace Mahjong.Unity.UI.Prototype
{
    /// <summary>
    /// Non-blocking V3 table presentation view (felt cloth, perspective continuous tile mesh,
    /// central compass mesh, and crisp SDF compass labels).
    /// </summary>
    public sealed partial class V3TableView : MonoBehaviour
    {
        private static readonly Color32 CyanLabelColor = new Color32(108, 236, 244, 255);
        private static readonly Color32 FallbackFeltColor = new Color32(19, 64, 72, 255);
        private static readonly Color GoldBadgeColor = new Color(0.98f, 0.78f, 0.16f, 0.96f);
        private static readonly Color CyanBadgeColor = new Color(0.18f, 0.86f, 0.96f, 0.96f);
        public const int MaxOwnTileSlots = 14;
        public const int MaxOpponentBubbleTiles = 14;
        public const int MaxOwnSleeveTiles = 6;

        private Image? _feltImage;
        private V3TableGraphic? _graphic;
        private V3TableGraphic? _handGraphic;
        private V3TableGraphic? _motionGraphic;
        private readonly V3MotionScheduler _motions = new V3MotionScheduler(16);
        internal sealed class PendingPublicCall
        {
            public ulong Sequence; public uint Ordinal; public V3MotionKind Kind;
            public int Seat, Group, Slot, Source; public uint[] Tiles = Array.Empty<uint>();
            public int[] Faces = Array.Empty<int>(); public V3MotionPose? Start; public bool Marked, EndMarked, Anonymous, Discard, OwnDiscard, ConsumedOwnDiscard, OwnDraw, AddedKan, Dora, OwnCall, Concealed, Replacement, StartDisabled;
            public V3MotionPose[] Starts = Array.Empty<V3MotionPose>();
            public bool[] Marks = Array.Empty<bool>(), RemainingMarks = Array.Empty<bool>(), RemainingDisabled = Array.Empty<bool>();
            public uint[] Remaining = Array.Empty<uint>(); public int[] RemainingFaces = Array.Empty<int>(); public V3MotionPose[] RemainingStarts = Array.Empty<V3MotionPose>();
        }
        private readonly Queue<PendingPublicCall> _pendingPublicCalls = new Queue<PendingPublicCall>();
        private bool _startingPendingPublicAction;
        private readonly HashSet<(int seat, int group)> _pendingPublicMelds = new HashSet<(int, int)>();
        private readonly HashSet<(ulong sequence, uint ordinal, int seat)> _reportedPublicMesh = new HashSet<(ulong, uint, int)>();
        // Optional controlled diagnostics: public coordinates and lifecycle only; no tile identities or per-frame logging.
        public Action<ulong, uint, int, string, string, int>? PublicCallDiagnostic { get; set; }
        private void ReportPublicCall(ulong sequence, uint ordinal, int seat, string phase, string reason = "")
            => PublicCallDiagnostic?.Invoke(sequence, ordinal, seat, phase, reason, Time.frameCount);
        public void ReportPlannedPublicCall(ulong sequence, uint ordinal, int seat, string kind)
            => ReportPublicCall(sequence, ordinal, seat, "planned", kind);
        public void ReportRejectedPublicCall(ulong sequence, uint ordinal, int seat, string reason)
            => ReportPublicCall(sequence, ordinal, seat, "rejected", reason);
        public void ReportPublicCallInspection(ulong sequence, uint ordinal, int seat, string facts)
            => ReportPublicCall(sequence, ordinal, seat, "inspected", facts);
        private void ReportPublicMesh(ulong sequence, uint ordinal, int seat)
        {
            if (PublicCallDiagnostic == null) return;
            if (_reportedPublicMesh.Contains((sequence, ordinal, seat))) return;
            if (_reportedPublicMesh.Count >= 256) _reportedPublicMesh.Clear();
            if (_reportedPublicMesh.Add((sequence, ordinal, seat))) ReportPublicCall(sequence, ordinal, seat, "first-mesh");
        }
        private V3PublicDrawMotion? _publicDrawMotion;
        private V3AnonymousKanMotion? _anonymousKan;
        private long _openingStarted = -1;
        private uint[]? _openingEntities, _openingIndicators;
        private uint? _openingDrawn;
        private readonly int[] _openingCounts = new int[4];
        private int _openingViewer, _openingDealer;
        private readonly V3SelectionMotion _selectionMotion = new V3SelectionMotion();
        private Rect _motionRect;
        private Rect _selectionRect;
        private V3MotionMode _motionMode = V3MotionMode.Normal;
        private int _beamStartDiagnostic;
        private readonly HashSet<uint> _markPulseIds = new HashSet<uint>();
        private bool _markExpiryFade;
        private bool _markExpiryAnimating;
        private long _markPulseStart;
        private Rect _markPulseRect;
        private long _riichiStickEnd;
        private long _doraFlipEnd;
        private ulong _orderedDoraSequence; private uint _orderedDoraOrdinal;
        private readonly Queue<int> _pendingDoraFlips = new Queue<int>();
        private long _winHighlightEnd;
        private bool _suppressBoardFlash = true;
        private long _remainingFlashUntil;
        private long _landingFlashStart;
        private long _landingFlashEnd;
        private readonly TextMeshProUGUI[] _windLabels = new TextMeshProUGUI[4];
        private TextMeshProUGUI? _roundLabel;
        private TextMeshProUGUI? _remainingLabel;
        private TextMeshProUGUI? _riichiSticksLabel;
        private TextMeshProUGUI? _honbaLabel;
        private RectTransform? _ownHandSlotsRoot;
        private readonly Button?[] _ownSlotButtons = new Button?[MaxOwnTileSlots];
        private readonly GameObject?[] _ownSlotMarkBadges = new GameObject?[MaxOwnTileSlots];
        private readonly Image?[] _ownSlotBadgeImages = new Image?[MaxOwnTileSlots];
        private readonly TextMeshProUGUI?[] _ownSlotBadgeTexts = new TextMeshProUGUI?[MaxOwnTileSlots];
        private RectTransform? _ownSleevePocketRoot;
        private TextMeshProUGUI? _ownSleeveHeaderText;
        private readonly GameObject?[] _ownSleeveCardRoots = new GameObject?[MaxOwnSleeveTiles];
        private readonly Image?[] _ownSleeveFaceImages = new Image?[MaxOwnSleeveTiles];
        private readonly TextMeshProUGUI?[] _ownSleeveFallbackTexts = new TextMeshProUGUI?[MaxOwnSleeveTiles];
        private readonly GameObject?[] _ownSleeveMarkBadges = new GameObject?[MaxOwnSleeveTiles];
        private int _visibleSleeveTileCount;
        private RectTransform? _opponentAnchorsRoot;
        private readonly Button?[] _opponentAnchorButtons = new Button?[4];
        private GameObject? _opponentBubbleBackdropGo;
        private RectTransform? _opponentBubbleRoot;
        private TextMeshProUGUI? _opponentBubbleTitle;
        private Button? _opponentBubbleCloseButton;
        private readonly GameObject?[] _opponentBubbleTileCards = new GameObject?[MaxOpponentBubbleTiles];
        private readonly Image?[] _opponentBubbleTileFaces = new Image?[MaxOpponentBubbleTiles];
        private readonly TextMeshProUGUI?[] _opponentBubbleTileFallbacks = new TextMeshProUGUI?[MaxOpponentBubbleTiles];
        private int _openBubbleSeat = -1;
        private int _visibleBubbleTileCount;
        private Sprite[]? _faceSprites;
        private TMP_FontAsset? _font;
        private V3Appearance _defaultAppearance = new V3Appearance();
        private V3TableRenderState? _currentState;
        private bool _initialized;

        public event Action<int>? OwnTileSlotClicked;
        public event Action<int>? OwnTileSlotPointerDown;
        public event Action<int>? OpponentAnchorClicked;

        public Image? FeltImage => _feltImage;
        public V3TableGraphic? Graphic => _graphic;
        public TextMeshProUGUI[] WindLabels => _windLabels;
        public TextMeshProUGUI? RoundLabel => _roundLabel;
        public TextMeshProUGUI? RemainingLabel => _remainingLabel;
        public TextMeshProUGUI? RiichiSticksLabel => _riichiSticksLabel;
        public TextMeshProUGUI? HonbaLabel => _honbaLabel;
        public string RoundLabelText => _roundLabel != null ? _roundLabel.text : string.Empty;
        public V3TableRenderState? CurrentState => _currentState;
        public bool IsInitialized => _initialized;
        public V3MotionMode MotionMode => _motionMode;
        public bool OpeningActive => _openingStarted >= 0;
        public int OpeningStartedCount { get; private set; }
        public bool HasActiveMotion => _motions.Tracks.Count != 0 || _publicDrawMotion != null || _anonymousKan != null || _openingStarted >= 0;
        public bool HasMotionToSettle => HasActiveMotion || _pendingPublicCalls.Count > 0 || _doraFlipEnd != 0;
        public bool HasPendingOwnCall
        {
            get { foreach (var pending in _pendingPublicCalls) if (pending.OwnCall || (pending.AddedKan && pending.Seat == 0)) return true; return false; }
        }

        /// <summary>Starts only after the presenter has consumed a verified fresh-round grant.</summary>
        public bool BeginOpeningPresentation(IReadOnlyList<uint>? initialHand = null)
        {
            if (_motionMode != V3MotionMode.Normal || _currentState == null || !_currentState.IsPrivateAuthorized ||
                _graphic == null || _handGraphic == null || _currentState.DealerSeat < 0 || _currentState.DealerSeat > 3 ||
                _currentState.ViewerSeat < 0 || _currentState.ViewerSeat > 3 || _currentState.Remaining != 69 ||
                _currentState.Hand.Count != 13 || _currentState.HandTileIds.Count != 13 || _currentState.DoraIndicators.Count != 1 ||
                _currentState.DoraIndicatorIds.Count != 1 || (_currentState.Drawn >= 0) != (_currentState.DealerSeat == 0) ||
                _currentState.DrawnTileId.HasValue != (_currentState.DealerSeat == 0) || HasActiveMotion) return false;
            var unique = new HashSet<uint>();
            foreach (uint id in _currentState.HandTileIds) if (id > 135 || !unique.Add(id)) return false;
            if (_currentState.DrawnTileId.HasValue && !unique.Add(_currentState.DrawnTileId.Value)) return false;
            if (_currentState.DoraIndicatorIds[0] > 135 || !unique.Add(_currentState.DoraIndicatorIds[0])) return false;
            for (int seat = 0; seat < 4; seat++)
                if (_currentState.Public[seat].Count != (seat == _currentState.DealerSeat ? 14 : 13)) return false;
            int[]? sources = null;
            if (initialHand != null && initialHand.Count == 13 && _currentState.HandTileIds.Count == 13)
            {
                var sourceSlots = new Dictionary<uint, int>();
                for (int i = 0; i < initialHand.Count; i++)
                    if (initialHand[i] > 135 || sourceSlots.ContainsKey(initialHand[i])) { sourceSlots.Clear(); break; }
                    else sourceSlots.Add(initialHand[i], i);
                if (sourceSlots.Count == 13)
                {
                    var mapped = new int[13];
                    bool valid = true;
                    for (int i = 0; i < mapped.Length; i++)
                    {
                        if (!sourceSlots.TryGetValue(_currentState.HandTileIds[i], out int source)) { valid = false; break; }
                        mapped[i] = source; sourceSlots.Remove(_currentState.HandTileIds[i]);
                    }
                    if (valid && sourceSlots.Count == 0) sources = mapped;
                }
            }
            _graphic.OpeningSources = _handGraphic.OpeningSources = sources;
            _openingEntities = _currentState.HandTileIds.ToArray();
            _openingIndicators = _currentState.DoraIndicatorIds.ToArray();
            _openingDrawn = _currentState.DrawnTileId;
            _openingViewer = _currentState.ViewerSeat; _openingDealer = _currentState.DealerSeat;
            for (int seat = 0; seat < 4; seat++) _openingCounts[seat] = _currentState.Public[seat].Count;
            _openingStarted = (long)(Time.realtimeSinceStartupAsDouble * 1000.0);
            OpeningStartedCount++;
            _motionRect = _graphic.rectTransform.rect;
            SampleOpening(_openingStarted);
            SyncOwnHandSlots(_currentState);
            return true;
        }

        private void SampleOpening(long now)
        {
            if (_openingStarted < 0 || _graphic == null || _handGraphic == null || _currentState == null) return;
            long elapsed = Math.Max(0, now - _openingStarted);
            if (V3OpeningTiming.IsComplete(elapsed)) { FastForwardMotion(); return; }
            _graphic.OpeningElapsed = _handGraphic.OpeningElapsed = elapsed;
            _graphic.OpeningDealer = _handGraphic.OpeningDealer = _currentState.DealerSeat;
            SetDoraFlip(0, _openingStarted + 480, now);
            _graphic.SetVerticesDirty();
            _handGraphic.SetVerticesDirty();
        }
        public int MotionStartedCount { get; private set; }
        public uint? ActiveMotionTileId => _motions.Tracks.Count != 0 ? _motions.Tracks[0].Plan.TileId : (uint?)null;
        public int ActiveMotionRiverIndex => _motions.Tracks.Count != 0 ? _motions.Tracks[0].Plan.RiverIndex : -1;
        public int ActiveMotionCount => _motions.Tracks.Count;
        public bool HasAnonymousKanMotion => _anonymousKan != null;
        public V3MotionPlan GetActiveMotion(int index) => _motions.Tracks[index].Plan;
        public int OpenOpponentBubbleSeat => _openBubbleSeat;
        public bool IsOpponentBubbleOpen => _opponentBubbleRoot != null && _opponentBubbleRoot.gameObject.activeSelf && _openBubbleSeat >= 1 && _openBubbleSeat <= 3;
        public RectTransform? OpponentBubbleRect => _opponentBubbleRoot;
        public RectTransform? OwnSleevePocketRect => _ownSleevePocketRoot;
        public int VisibleOpponentBubbleTileCount => _visibleBubbleTileCount;
        public int VisibleOwnSleeveTileCount => _visibleSleeveTileCount;

        public Button? GetOpponentAnchorButton(int screenSeat) =>
            screenSeat >= 1 && screenSeat <= 3 ? _opponentAnchorButtons[screenSeat] : null;

        public GameObject? GetOpponentBubbleObject() =>
            _opponentBubbleRoot != null ? _opponentBubbleRoot.gameObject : null;

        public GameObject? GetOpponentBubbleBackdropObject() => _opponentBubbleBackdropGo;
        public int ActiveOwnSlotCount
        {
            get
            {
                int count = 0;
                for (int i = 0; i < _ownSlotButtons.Length; i++)
                {
                    if (_ownSlotButtons[i] != null && _ownSlotButtons[i]!.gameObject.activeSelf) count++;
                }
                return count;
            }
        }

        public Button? GetOwnSlotButton(int slotIndex) =>
            slotIndex >= 0 && slotIndex < _ownSlotButtons.Length ? _ownSlotButtons[slotIndex] : null;

        public GameObject? GetOwnSlotObject(int slotIndex) =>
            GetOwnSlotButton(slotIndex)?.gameObject;

        public void Initialize(V3TableResources resources, TMP_FontAsset? font, bool renderOwnHand = true)
        {
            if (resources == null) throw new ArgumentNullException(nameof(resources));
            if (_initialized) return;

            _defaultAppearance = resources.DefaultAppearance;
            _faceSprites = resources.FaceSprites;
            _font = font;

            var rect = GetComponent<RectTransform>();
            if (rect == null) rect = gameObject.AddComponent<RectTransform>();
            Stretch(rect);

            var feltGo = new GameObject("V3FeltBackground", typeof(RectTransform), typeof(Image));
            feltGo.transform.SetParent(transform, false);
            Stretch((RectTransform)feltGo.transform);
            _feltImage = feltGo.GetComponent<Image>();
            _feltImage.raycastTarget = false;
            _feltImage.preserveAspect = false;
            if (resources.FeltSprite != null)
            {
                _feltImage.sprite = resources.FeltSprite;
                _feltImage.color = Color.white;
            }
            else
            {
                _feltImage.color = FallbackFeltColor;
            }

            var dimGo = new GameObject("V3FeltVignette", typeof(RectTransform), typeof(Image));
            dimGo.transform.SetParent(transform, false);
            Stretch((RectTransform)dimGo.transform);
            var dimImg = dimGo.GetComponent<Image>();
            dimImg.raycastTarget = false;
            dimImg.color = new Color(0.04f, 0.10f, 0.20f, 0.12f);

            var graphicGo = new GameObject("V3ContinuousTileMesh", typeof(RectTransform), typeof(CanvasRenderer), typeof(V3TableGraphic));
            graphicGo.transform.SetParent(transform, false);
            Stretch((RectTransform)graphicGo.transform);
            _graphic = graphicGo.GetComponent<V3TableGraphic>();
            _graphic.raycastTarget = false;
            _graphic.Perspective = resources.Config.perspective;
            _graphic.RenderOwnHand = renderOwnHand;
            _graphic.Model.Skin = CloneAppearance(_defaultAppearance);
            if (resources.HasAllFaceSprites)
            {
                _graphic.Init(resources.FaceSprites);
            }

            var handGo = new GameObject("V3OwnHandMesh", typeof(RectTransform), typeof(CanvasRenderer), typeof(V3TableGraphic));
            handGo.transform.SetParent(transform, false);
            Stretch((RectTransform)handGo.transform);
            _handGraphic = handGo.GetComponent<V3TableGraphic>();
            _handGraphic.HandOnlyLayer = true;
            _handGraphic.RenderOwnHand = false;
            _handGraphic.raycastTarget = false;
            _handGraphic.ShareFaceSheet(_graphic);
            _handGraphic.SelectionMotion = _selectionMotion;
            _graphic.SelectionMotion = _selectionMotion;
            _graphic.HideOwnHand = false;

            var motionGo = new GameObject("V3MotionMesh", typeof(RectTransform), typeof(CanvasRenderer), typeof(V3TableGraphic));
            motionGo.transform.SetParent(transform, false);
            Stretch((RectTransform)motionGo.transform);
            _motionGraphic = motionGo.GetComponent<V3TableGraphic>();
            _motionGraphic.MotionLayer = true;
            _motionGraphic.Perspective = _graphic.Perspective;
            _motionGraphic.raycastTarget = false;
            _motionGraphic.ShareFaceSheet(_graphic);
            _graphic.Motions = _motions;
            _graphic.PendingMelds = _pendingPublicMelds;
            _graphic.PendingCalls = _pendingPublicCalls;
            _handGraphic.Motions = _motions;
            _handGraphic.PendingCalls = _pendingPublicCalls;
            _motionGraphic.Motions = _motions;
            _motionGraphic.PendingCalls = _pendingPublicCalls;
            _motionGraphic.PublicCallRendered = ReportPublicMesh;

            for (int s = 0; s < 4; s++)
            {
                _windLabels[s] = CreateCompassLabel($"V3CompassWind_{s}", font, 19f, Color.white, s);
            }

            _roundLabel = CreateCompassLabel("V3CompassRound", font, 20f, CyanLabelColor, 0);
            _remainingLabel = CreateCompassLabel("V3CompassRemaining", font, 16f, CyanLabelColor, 0);
            _riichiSticksLabel = CreateCompassLabel("V3CompassRiichiSticks", font, 14f, Color.white, 0);
            _honbaLabel = CreateCompassLabel("V3CompassHonba", font, 14f, Color.white, 0);
            InitializeTenpai();
            InitializeDeclarations(font);

            CreateOpponentBubbleBackdrop();
            CreateOpponentAnchors();
            CreateOwnHandSlots(font);
            CreateOwnSleevePocket(font);
            CreateOpponentBubble(font);
            InitializeWall(font);

            _initialized = true;
            Clear();
        }

        public void ApplyState(V3TableRenderState state)
        {
            if (!_initialized || _graphic == null) return;
            if (state == null) throw new ArgumentNullException(nameof(state));
            PrepareTenpai(state);
            if (_markPulseIds.Count > 0)
            {
                V3Appearance? previousSkin = _currentState?.Skin;
                bool geometryMatches = previousSkin != null && previousSkin.scales.Length > 0 && state.Skin.scales.Length > 0 &&
                    previousSkin.offsets.Length > 0 && state.Skin.offsets.Length > 0 &&
                    previousSkin.scales[0] == state.Skin.scales[0] && previousSkin.offsets[0] == state.Skin.offsets[0];
                if (!state.IsPrivateAuthorized || !_markPulseIds.IsSubsetOf(state.AuthorizedMarkedIds)) ClearMarkPulse();
                else if (!geometryMatches)
                {
                    if (_markExpiryFade) { CompleteMarkExpiry(); _markPulseRect = _graphic.rectTransform.rect; }
                    else ClearMarkPulse();
                }
            }
            if (!state.IsPrivateAuthorized)
            {
                ClearMarkPulse();
                ClearDeclarations(resetCoordinate: false);
                _doraFlipEnd = 0; _pendingDoraFlips.Clear(); SetDoraFlip(-1, 0, 0);
                _riichiStickEnd = 0; _graphic.RiichiMovingSeat = -1;
                ClearWinHighlight();
            }
            long selectionNow = (long)(Time.realtimeSinceStartupAsDouble * 1000.0);
            if (!_suppressBoardFlash && _motionMode != V3MotionMode.Off && _currentState != null &&
                _currentState.HasBoardData && state.HasBoardData && _currentState.Remaining != state.Remaining)
                _remainingFlashUntil = selectionNow + 100;
            _suppressBoardFlash = false;
            bool sameHand = _currentState != null && _currentState.IsPrivateAuthorized && state.IsPrivateAuthorized &&
                _currentState.Hand.Count == state.Hand.Count && _currentState.Drawn == state.Drawn &&
                _currentState.Skin.scales.Length > 0 && state.Skin.scales.Length > 0 &&
                _currentState.Skin.offsets.Length > 0 && state.Skin.offsets.Length > 0 &&
                _currentState.Skin.scales[0] == state.Skin.scales[0] && _currentState.Skin.offsets[0] == state.Skin.offsets[0];
            if (sameHand)
                for (int i = 0; i < state.Hand.Count; i++)
                    if (_currentState!.Hand[i] != state.Hand[i]) { sameHand = false; break; }
            if (sameHand && _currentState!.Selected != state.Selected)
                foreach (V3MotionTrack track in _motions.Tracks)
                    if (track.Plan.Kind == V3MotionKind.Draw || track.Plan.Kind == V3MotionKind.RinshanDraw || track.Plan.Kind == V3MotionKind.HandReorder || track.Plan.Kind == V3MotionKind.SleeveDraw || track.Plan.Kind == V3MotionKind.SleeveRinshan)
                    { FastForwardMotion(); break; }
            float selectionHeight = SelectionLiftFor(state);
            float previousHeight = _currentState == null ? selectionHeight : SelectionLiftFor(_currentState);
            if (!sameHand)
            {
                _selectionMotion.Clear();
                _selectionMotion.Retarget(state.Selected, selectionHeight, selectionNow, 0);
            }
            else if (_currentState!.Selected != state.Selected || selectionHeight != previousHeight)
                _selectionMotion.Retarget(state.Selected, selectionHeight, selectionNow, _motionMode == V3MotionMode.Off ? 0 : 90);
            _selectionRect = _graphic.rectTransform.rect;
            _graphic.SelectionNow = selectionNow;
            if (_handGraphic != null) _handGraphic.SelectionNow = selectionNow;
            SetSelectionLayer(_selectionMotion.Active(selectionNow));
            if (HasActiveMotion || _pendingPublicCalls.Count > 0)
            {
                V3Appearance? oldSkin = _currentState?.Skin;
                bool sameGeometry = oldSkin != null && oldSkin.scales.Length > 4 && state.Skin.scales.Length > 4 &&
                    oldSkin.offsets.Length > 4 && state.Skin.offsets.Length > 4 &&
                    oldSkin.riverDepth == state.Skin.riverDepth &&
                    oldSkin.scales[0] == state.Skin.scales[0] && oldSkin.scales[4] == state.Skin.scales[4] &&
                    oldSkin.offsets[0] == state.Skin.offsets[0] && oldSkin.offsets[4] == state.Skin.offsets[4];
                bool valid = state.IsPrivateAuthorized && sameGeometry && _motionGraphic != null;
                bool GroupStillMatches(int seat, int groupIndex, bool anonymous, uint[]? tiles, int[]? faces)
                {
                    if (seat < 1 || seat > 3 || groupIndex < 0 || groupIndex >= state.Public[seat].Groups.Count) return false;
                    V3Group group = state.Public[seat].Groups[groupIndex];
                    if (anonymous)
                    {
                        if (group.Called != -1 || group.Added || group.Values.Length != 4) return false;
                        for (int i = 0; i < 4; i++) if (group.Values[i] != -1 || group.TileIds[i].HasValue) return false;
                        return true;
                    }
                    if (tiles == null || faces == null || group.Values.Length != tiles.Length) return false;
                    for (int i = 0; i < tiles.Length; i++)
                        if (group.Values[i] != faces[i] || (group.TileIds[i].HasValue && group.TileIds[i] != tiles[i])) return false;
                    return true;
                }
                if (_anonymousKan != null && !GroupStillMatches(_anonymousKan.ScreenSeat, _anonymousKan.Group, true, null, null)) valid = false;
                foreach (var pending in _pendingPublicCalls)
                {
                    if (pending.ConsumedOwnDiscard)
                    {
                        if (!OwnRemainingMatches(state, pending.Remaining, false)) valid = false;
                    }
                    else if (pending.OwnCall)
                    {
                        if (!OwnRemainingMatches(state, pending.Remaining, pending.Replacement)) valid = false;
                        if (pending.Group < 0 || pending.Group >= state.Public[0].Groups.Count || pending.Tiles.Length != pending.Faces.Length) valid = false;
                        else
                        {
                            var target = state.Public[0].Groups[pending.Group];
                            if (target.Values.Length != pending.Tiles.Length) valid = false;
                            else for (int i = 0; i < pending.Tiles.Length; i++)
                                if (target.Values[i] != (pending.Concealed && (i == 0 || i == 3) ? -1 : pending.Faces[i]) ||
                                    (target.TileIds[i].HasValue && target.TileIds[i] != pending.Tiles[i])) valid = false;
                        }
                    }
                    else if (pending.Dora)
                    {
                        if (pending.Slot < 0 || pending.Slot >= state.DoraIndicators.Count || pending.Faces.Length != 1 || state.DoraIndicators[pending.Slot] != pending.Faces[0]) valid = false;
                    }
                    else if (pending.AddedKan)
                    {
                        if (pending.Seat == 0 && !OwnRemainingMatches(state, pending.Remaining, pending.Replacement)) valid = false;
                        if (pending.Seat < 0 || pending.Seat > 3 || pending.Group < 0 || pending.Group >= state.Public[pending.Seat].Groups.Count ||
                            pending.Tiles.Length != 1 || pending.Faces.Length != 1) valid = false;
                        else
                        {
                            var target = state.Public[pending.Seat].Groups[pending.Group];
                            if (!target.Added || target.AddedValue != pending.Faces[0] || target.AddedTileId != pending.Tiles[0]) valid = false;
                        }
                    }
                    else if (pending.OwnDraw)
                    {
                        if (pending.Seat != 0 || pending.Tiles.Length != 1 || pending.Faces.Length != 1 ||
                            pending.Slot != state.Hand.Count || state.DrawnTileId != pending.Tiles[0] || state.Drawn != pending.Faces[0]) valid = false;
                    }
                    else if (pending.Discard)
                    {
                        if (pending.Seat < 0 || pending.Seat > 3 || pending.Slot < 0 || pending.Tiles.Length != 1 || pending.Faces.Length != 1 ||
                            pending.Slot >= state.Public[pending.Seat].River.Count ||
                            pending.Slot >= state.Public[pending.Seat].RiverTileIds.Count ||
                            state.Public[pending.Seat].River[pending.Slot] != pending.Faces[0] ||
                            state.Public[pending.Seat].RiverTileIds[pending.Slot] != pending.Tiles[0] ||
                            (pending.Slot < state.Public[pending.Seat].RiverMarked.Count && state.Public[pending.Seat].RiverMarked[pending.Slot]) != (pending.OwnDiscard ? pending.EndMarked : pending.Marked)) valid = false;
                        if (pending.OwnDiscard)
                        {
                            if (state.HandTileIds.Count != state.Hand.Count || pending.Remaining.Length != state.Hand.Count + (state.DrawnTileId.HasValue ? 1 : 0)) valid = false;
                            else for (int i = 0; i < pending.Remaining.Length; i++)
                                if ((i < state.Hand.Count ? state.HandTileIds[i] : state.DrawnTileId) != pending.Remaining[i]) valid = false;
                        }
                    }
                    else if (!GroupStillMatches(pending.Seat, pending.Group, pending.Anonymous, pending.Tiles, pending.Faces)) valid = false;
                }
                if (_openingStarted >= 0)
                {
                    if (_openingEntities == null || _openingIndicators == null || state.ViewerSeat != _openingViewer || state.DealerSeat != _openingDealer ||
                        state.DrawnTileId != _openingDrawn || state.HandTileIds.Count != _openingEntities.Length ||
                        state.DoraIndicatorIds.Count != _openingIndicators.Length) valid = false;
                    else
                    {
                        for (int i = 0; i < state.HandTileIds.Count; i++)
                            if (state.HandTileIds[i] != _openingEntities[i]) valid = false;
                        for (int i = 0; i < state.DoraIndicatorIds.Count; i++)
                            if (state.DoraIndicatorIds[i] != _openingIndicators[i]) valid = false;
                        for (int i = 0; i < 4; i++)
                            if (state.Public[i].Count != _openingCounts[i]) valid = false;
                    }
                }
                if (_publicDrawMotion != null && (!state.Public[_publicDrawMotion.ScreenSeat].SplitDraw ||
                    state.Public[_publicDrawMotion.ScreenSeat].Count != _currentState?.Public[_publicDrawMotion.ScreenSeat].Count)) valid = false;
                if (_publicDrawMotion != null)
                {
                    int group = _publicDrawMotion.ScreenSeat;
                    if (oldSkin == null || oldSkin.scales.Length <= group || state.Skin.scales.Length <= group ||
                        oldSkin.offsets.Length <= group || state.Skin.offsets.Length <= group ||
                        oldSkin.scales[group] != state.Skin.scales[group] || oldSkin.offsets[group] != state.Skin.offsets[group]) valid = false;
                }
                foreach (V3MotionTrack track in _motions.Tracks)
                {
                    int seat = track.Plan.ScreenSeat, index = track.Plan.RiverIndex;
                    if (track.Plan.Kind == V3MotionKind.BeamOut) continue;
                    if (track.Plan.Kind == V3MotionKind.HandReorder || track.Plan.Kind == V3MotionKind.Draw || track.Plan.Kind == V3MotionKind.RinshanDraw || track.Plan.Kind == V3MotionKind.BeamIn || track.Plan.Kind == V3MotionKind.SleeveDraw || track.Plan.Kind == V3MotionKind.SleeveRinshan)
                    {
                        int face = index < state.Hand.Count ? state.Hand[index] : index == state.Hand.Count ? state.Drawn : -1;
                        bool marked = index < state.Hand.Count ? index < state.HandMarked.Count && state.HandMarked[index] :
                            index == state.Hand.Count && state.Drawn >= 0 && state.DrawnMarked;
                        if (face != track.Plan.EndFace || marked != track.Plan.EndMarked) valid = false;
                        if (state.HandTileIds.Count == state.Hand.Count)
                        {
                            uint? entity = index < state.Hand.Count ? state.HandTileIds[index] :
                                index == state.Hand.Count ? state.DrawnTileId : null;
                            if (entity.HasValue && entity.Value != track.Plan.TileId) valid = false;
                        }
                        continue;
                    }
                    if (track.Plan.MeldGroup >= 0)
                    {
                        int groupIndex = track.Plan.MeldGroup, slot = track.Plan.MeldSlot, skinGroup = seat + 8;
                        V3Group? targetGroup = groupIndex < state.Public[seat].Groups.Count ? state.Public[seat].Groups[groupIndex] : null;
                        bool added = targetGroup != null && slot == targetGroup.Values.Length && targetGroup.Added;
                        if (targetGroup == null || slot < 0 || (!added && slot >= targetGroup.Values.Length) ||
                            (added ? targetGroup.AddedValue : targetGroup.Values[slot]) != track.Plan.EndFace ||
                            (added ? targetGroup.AddedMarked : targetGroup.Marked[slot]) != track.Plan.EndMarked ||
                            oldSkin == null || oldSkin.scales.Length <= skinGroup || state.Skin.scales.Length <= skinGroup ||
                            oldSkin.offsets.Length <= skinGroup || state.Skin.offsets.Length <= skinGroup ||
                            oldSkin.scales[skinGroup] != state.Skin.scales[skinGroup] || oldSkin.offsets[skinGroup] != state.Skin.offsets[skinGroup] ||
                            oldSkin.meldDepth != state.Skin.meldDepth) valid = false;
                        continue;
                    }
                    int group = seat + 4;
                    if (oldSkin == null || oldSkin.scales.Length <= group || state.Skin.scales.Length <= group ||
                        oldSkin.offsets.Length <= group || state.Skin.offsets.Length <= group ||
                        oldSkin.scales[group] != state.Skin.scales[group] || oldSkin.offsets[group] != state.Skin.offsets[group]) valid = false;
                    if (_currentState == null || _currentState.Public[seat].Marker != state.Public[seat].Marker ||
                        index >= state.Public[seat].River.Count || state.Public[seat].River[index] != track.Plan.Face ||
                        (index < state.Public[seat].RiverMarked.Count && state.Public[seat].RiverMarked[index]) != track.Plan.EndMarked)
                        valid = false;
                }
                if (!valid) FastForwardMotion("projection-or-geometry-changed");
                else _motionGraphic!.Model = state;
            }

            // Keep configured theme appearance unless caller explicitly overrides palettes/presets.
            state.Skin.facePalette ??= _defaultAppearance.facePalette;
            state.Skin.edgePalette ??= _defaultAppearance.edgePalette;
            state.Skin.backPalette ??= _defaultAppearance.backPalette;

            _currentState = state;
            _graphic.Model = state;
            _graphic.SetVerticesDirty();
            if (_handGraphic != null) { _handGraphic.Model = state; _handGraphic.SetVerticesDirty(); }

            for (int s = 0; s < 4; s++)
            {
                var label = _windLabels[s];
                if (label == null) continue;
                int wind = state.Wind(s);
                label.text = state.HasBoardData && wind >= 0 && wind < V3TableRenderState.Winds.Length
                    ? V3TableRenderState.Winds[wind].ToString()
                    : string.Empty;
                bool activeTurn = state.HasBoardData && (state.Public[s].IsCurrentTurn || state.CurrentTurnSeat == s);
                label.color = activeTurn ? new Color32(255, 232, 140, 255) : Color.white;
            }

            if (_roundLabel != null)
            {
                _roundLabel.text = state.HasBoardData && !string.IsNullOrEmpty(state.RoundName) ? state.RoundName : "-";
            }

            if (_remainingLabel != null)
            {
                _remainingLabel.text = state.HasBoardData ? $"余 {state.Remaining}" : "-";
                _remainingLabel.color = selectionNow < _remainingFlashUntil ? GoldBadgeColor : CyanLabelColor;
            }

            string mul = _roundLabel?.font != null && _roundLabel.font.HasCharacter('×') ? "×" : "x";
            if (_riichiSticksLabel != null)
            {
                _riichiSticksLabel.text = state.HasBoardData ? $"{mul}{state.RiichiSticks}" : "-";
            }

            if (_honbaLabel != null)
            {
                _honbaLabel.text = state.HasBoardData ? $"{mul}{state.Honba}" : "-";
            }

            PositionCompassLabels();
            SyncOwnHandSlots(state);
            SyncOwnSleevePocket(state);
            SyncOpponentAnchors(state);
            SyncOpponentBubble(state);
            SyncWall(state);
            LayoutTenpai();
        }

        public void SetMotionMode(V3MotionMode mode)
        {
            if (mode < V3MotionMode.Normal || mode > V3MotionMode.Off) throw new ArgumentOutOfRangeException(nameof(mode));
            if (_markExpiryFade) CompleteMarkExpiry(); else ClearMarkPulse();
            FastForwardMotion();
            ClearDeclarations(resetCoordinate: false);
            _motionMode = mode;
            if (mode == V3MotionMode.Off && _currentState != null)
            {
                _remainingFlashUntil = 0;
                if (_remainingLabel != null) _remainingLabel.color = CyanLabelColor;
                _selectionMotion.Retarget(_currentState.Selected, SelectionLiftFor(_currentState),
                    (long)(Time.realtimeSinceStartupAsDouble * 1000.0), 0);
                SetSelectionLayer(false);
                _handGraphic?.SetVerticesDirty();
                SyncOwnHandSlots(_currentState);
            }
        }

        public bool TryCaptureOwnDraw(out V3MotionPose pose, out bool marked)
        {
            pose = default;
            marked = false;
            if (_graphic == null || _currentState == null || !_currentState.IsPrivateAuthorized) return false;
            marked = _currentState.DrawnMarked;
            return _graphic.TryOwnDrawFace(out pose);
        }

        public bool TryCaptureOwnDraw(out V3MotionPose pose, out bool marked, out bool disabled)
        {
            disabled = _currentState?.DrawnDisabled ?? false;
            return TryCaptureOwnDraw(out pose, out marked);
        }

        public bool TryCaptureOwnSlot(int slot, out V3MotionPose pose, out bool marked, out bool disabled)
        {
            pose = default; marked = false; disabled = false;
            if (_graphic == null || _currentState == null || !_currentState.IsPrivateAuthorized || slot < 0)
                return false;
            if (slot == _currentState.Hand.Count && _currentState.Drawn >= 0)
            {
                marked = _currentState.DrawnMarked;
                disabled = _currentState.DrawnDisabled;
            }
            else if (slot < _currentState.Hand.Count)
            {
                marked = slot < _currentState.HandMarked.Count && _currentState.HandMarked[slot];
                disabled = slot < _currentState.HandDisabled.Count && _currentState.HandDisabled[slot];
            }
            else return false;
            return _graphic.TryOwnSlotFace(slot, out pose);
        }

        public bool TryCapturePrivateCard(RectTransform card, out V3MotionPose pose)
        {
            pose = default;
            if (card == null || !card.gameObject.activeInHierarchy || _graphic == null || _currentState?.IsPrivateAuthorized != true) return false;
            Rect rect = _graphic.rectTransform.rect;
            if (rect.width <= .001f || rect.height <= .001f) return false;
            var corners = new Vector3[4]; card.GetWorldCorners(corners);
            V3MotionPoint Point(int i)
            {
                Vector3 p = _graphic.rectTransform.InverseTransformPoint(corners[i]);
                return new V3MotionPoint((p.x - rect.xMin) * 1080f / rect.width, (rect.yMax - p.y) * 600f / rect.height);
            }
            pose = new V3MotionPose(Point(1), Point(2), Point(3), Point(0));
            return true;
        }

        public bool TryCaptureCalledRiver(uint tileId, int screenSeat, int index, out V3MotionPose pose, out bool marked)
        {
            marked = false;
            PendingPublicCall? waiting = null;
            foreach (var pending in _pendingPublicCalls)
                if (pending.Discard && pending.Seat == screenSeat && pending.Tiles.Length == 1 && pending.Tiles[0] == tileId && pending.Starts.Length == 1)
                {
                    if (waiting != null) { pose = default; return false; }
                    waiting = pending;
                }
            if (waiting != null)
            {
                foreach (V3MotionTrack track in _motions.Tracks)
                    if (track.Plan.TileId == tileId) { pose = default; return false; }
                pose = waiting.Starts[0]; marked = waiting.Marked; return true;
            }
            foreach (V3MotionTrack track in _motions.Tracks)
                if (track.Plan.Kind == V3MotionKind.Discard && track.Plan.TileId == tileId && track.Plan.ScreenSeat == screenSeat)
                {
                    // Continue from the pose actually emitted by the previous mesh,
                    // not a newer clock sample that has never been displayed.
                    if (_motionGraphic == null || !_motionGraphic.TryGetRenderedDiscard(track, out pose)) pose = track.Plan.Start;
                    marked = track.Plan.EndMarked; return true;
                }
            if (_graphic != null && _currentState != null && screenSeat >= 0 && screenSeat < 4)
            {
                var flags = _currentState.Public[screenSeat].RiverMarked;
                marked = index >= 0 && index < flags.Count && flags[index];
                return _graphic.TryRiverFace(screenSeat, index, out pose);
            }
            pose = default; return false;
        }

        // Called only after Presenter has uniquely reconciled the public event and
        // target meld. A discard already owned by an animation is removed alone;
        // unrelated tracks and queued events retain their original coordinates.
        public bool HasMovingDiscard(uint tileId, int screenSeat)
        {
            foreach (var pending in _pendingPublicCalls)
                if (pending.Discard && pending.Seat == screenSeat && pending.Tiles.Length == 1 && pending.Tiles[0] == tileId) return true;
            foreach (var track in _motions.Tracks)
                if (track.Plan.Kind == V3MotionKind.Discard && track.Plan.TileId == tileId && track.Plan.ScreenSeat == screenSeat) return true;
            return false;
        }

        public bool TryTransferCalledDiscard(uint tileId, int screenSeat, ulong sequence, uint ordinal)
        {
            if (screenSeat < 0 || screenSeat > 3) return false;
            PendingPublicCall? match = null;
            foreach (var pending in _pendingPublicCalls)
                if (pending.Discard && pending.Seat == screenSeat && pending.Tiles.Length == 1 &&
                    pending.Tiles[0] == tileId && V3ConfirmedQueueAdmission.Compare(pending.Sequence, pending.Ordinal, sequence, ordinal) < 0)
                { if (match != null) return false; match = pending; }
            int tracks = 0;
            foreach (var track in _motions.Tracks)
                if (track.Plan.Kind == V3MotionKind.Discard && track.Plan.TileId == tileId && track.Plan.ScreenSeat == screenSeat &&
                    V3ConfirmedQueueAdmission.Compare(track.Plan.EventSeq, track.Plan.EventOrdinal, sequence, ordinal) < 0) tracks++;
            if (tracks + (match != null ? 1 : 0) != 1) return false;
            if (match != null)
            {
                if (match.OwnDiscard)
                {
                    match.ConsumedOwnDiscard = true; match.OwnDiscard = false; match.Discard = false;
                    match.Tiles = Array.Empty<uint>(); match.Faces = Array.Empty<int>(); match.Starts = Array.Empty<V3MotionPose>();
                }
                else
                {
                    int count = _pendingPublicCalls.Count;
                    for (int i = 0; i < count; i++)
                    {
                        var item = _pendingPublicCalls.Dequeue();
                        if (!ReferenceEquals(item, match)) _pendingPublicCalls.Enqueue(item);
                    }
                }
                ReportPublicCall(match.Sequence, match.Ordinal, screenSeat, "interrupted", "claimed-by-public-call");
            }
            else if (!_motions.TryTakeDiscard(tileId, screenSeat, sequence, ordinal)) return false;
            _graphic?.SetVerticesDirty(); _motionGraphic?.SetVerticesDirty();
            return true;
        }

        private static bool OwnRemainingMatches(V3TableRenderState state, IReadOnlyList<uint> remaining, bool replacementPending)
        {
            if (state.HandTileIds.Count != state.Hand.Count ||
                remaining.Count != state.Hand.Count + (!replacementPending && state.DrawnTileId.HasValue ? 1 : 0)) return false;
            for (int i = 0; i < remaining.Count; i++)
                if ((i < state.Hand.Count ? state.HandTileIds[i] : state.DrawnTileId) != remaining[i]) return false;
            return true;
        }

        public bool BeginConfirmedOwnCall(ulong sequence, uint ordinal, V3MotionKind kind, int groupIndex,
            IReadOnlyList<uint> tiles, IReadOnlyList<int> faces, IReadOnlyList<V3MotionPose> starts, IReadOnlyList<bool> marked,
            IReadOnlyList<uint> remaining, IReadOnlyList<int> remainingFaces, IReadOnlyList<V3MotionPose> remainingStarts,
            IReadOnlyList<bool> remainingMarked, IReadOnlyList<bool> remainingDisabled, bool concealed = false, bool replacementPending = false)
        {
            bool RejectOwnCall(string reason) { ReportPublicCall(sequence, ordinal, 0, "rejected", "own-call-" + reason); return false; }
            if (_motionMode == V3MotionMode.Off || _graphic == null || _motionGraphic == null ||
                _currentState == null || !_currentState.IsPrivateAuthorized || !isActiveAndEnabled ||
                (kind != V3MotionKind.Chi && kind != V3MotionKind.Pon && kind != V3MotionKind.Kan) ||
                tiles.Count != (kind == V3MotionKind.Kan ? 4 : 3) ||
                starts.Count != tiles.Count || marked.Count != tiles.Count || faces.Count != tiles.Count || groupIndex < 0 ||
                groupIndex >= _currentState.Public[0].Groups.Count || remaining.Count != remainingStarts.Count ||
                remaining.Count != remainingMarked.Count || remaining.Count != remainingDisabled.Count || remaining.Count != remainingFaces.Count) return RejectOwnCall("view-or-input");
            V3Group group = _currentState.Public[0].Groups[groupIndex];
            if (group.Values.Length != tiles.Count || new HashSet<uint>(tiles).Count != tiles.Count ||
                (concealed && (kind != V3MotionKind.Kan || group.Called != -1)) || (!concealed && group.Called < 0)) return RejectOwnCall("group");
            if (replacementPending && (kind != V3MotionKind.Kan || _currentState.Drawn < 0)) return RejectOwnCall("replacement");
            if (!OwnRemainingMatches(_currentState, remaining, replacementPending)) return RejectOwnCall("remaining");
            var identities = new HashSet<uint>(tiles);
            for (int i = 0; i < remaining.Count; i++)
            {
                int targetFace = i < _currentState.Hand.Count ? _currentState.Hand[i] : _currentState.Drawn;
                if (remaining[i] > 135 || !identities.Add(remaining[i]) || remainingFaces[i] < 0 ||
                    remainingFaces[i] > 36 || remainingFaces[i] != targetFace) return RejectOwnCall("remaining-face");
            }
            var ends = new V3MotionPose[tiles.Count];
            for (int i = 0; i < tiles.Count; i++)
                if (tiles[i] > 135 || faces[i] < 0 || faces[i] > 36 ||
                    group.Values[i] != (concealed && (i == 0 || i == 3) ? -1 : faces[i]) ||
                    !_graphic.TryMeldFace(0, groupIndex, i, out ends[i])) return RejectOwnCall("target-geometry");
            if (!_startingPendingPublicAction && V3ConfirmedQueueAdmission.MustWait(HasActiveMotion, _doraFlipEnd != 0, _pendingPublicCalls.Count))
            {
                ulong lastSeq = _anonymousKan?.Sequence ?? 0; uint lastOrdinal = _anonymousKan?.Ordinal ?? 0;
                foreach (var track in _motions.Tracks)
                {
                    for (int i = 0; i < tiles.Count; i++) if (track.Plan.TileId == tiles[i]) return false;
                    if (V3ConfirmedQueueAdmission.Compare(track.Plan.EventSeq, track.Plan.EventOrdinal, lastSeq, lastOrdinal) > 0)
                    { lastSeq = track.Plan.EventSeq; lastOrdinal = track.Plan.EventOrdinal; }
                }
                foreach (var pending in _pendingPublicCalls)
                {
                    foreach (uint id in pending.Tiles) for (int i = 0; i < tiles.Count; i++) if (id == tiles[i]) return false;
                    lastSeq = pending.Sequence; lastOrdinal = pending.Ordinal;
                }
                if (_pendingPublicCalls.Count >= 8 || V3ConfirmedQueueAdmission.Compare(sequence, ordinal, lastSeq, lastOrdinal) <= 0 || !_pendingPublicMelds.Add((0, groupIndex))) return false;
                _pendingPublicCalls.Enqueue(new PendingPublicCall { OwnCall = true, Sequence = sequence, Ordinal = ordinal, Seat = 0, Group = groupIndex,
                    Kind = kind, Concealed = concealed, Replacement = replacementPending, Tiles = new List<uint>(tiles).ToArray(), Faces = new List<int>(faces).ToArray(),
                    Starts = new List<V3MotionPose>(starts).ToArray(), Marks = new List<bool>(marked).ToArray(), Remaining = new List<uint>(remaining).ToArray(),
                    RemainingFaces = new List<int>(remainingFaces).ToArray(), RemainingStarts = new List<V3MotionPose>(remainingStarts).ToArray(),
                    RemainingMarks = new List<bool>(remainingMarked).ToArray(), RemainingDisabled = new List<bool>(remainingDisabled).ToArray() });
                _motionRect = _graphic.rectTransform.rect; _motionGraphic.Model = _currentState;
                _graphic.SetVerticesDirty(); _handGraphic?.SetVerticesDirty(); _motionGraphic.SetVerticesDirty(); return true;
            }
            if (!_startingPendingPublicAction) FastForwardMotion();
            long now = (long)(Time.realtimeSinceStartupAsDouble * 1000.0);
            long duration = _motionMode == V3MotionMode.Reduced ? 80 : kind == V3MotionKind.Kan ? 280 : kind == V3MotionKind.Pon ? 260 : 240;
            for (int i = 0; i < tiles.Count; i++)
            {
                var plan = new V3MotionPlan(tiles[i], 0, sequence, ordinal, starts[i], ends[i], duration,
                    face: faces[i], marked: marked[i], kind: kind, endMarked: group.Marked[i], meldGroup: groupIndex, meldSlot: i,
                    endFace: group.Values[i]);
                if (!(i == 0 ? _motions.TryAdd(plan, now) : _motions.TryAddCompanion(plan, now)))
                { if (_startingPendingPublicAction) _motions.Cancel(); else FastForwardMotion(); return false; }
            }
            _motionRect = _graphic.rectTransform.rect;
            _motionGraphic.Model = _currentState; _motionGraphic.MotionNow = now;
            for (int i = 0; i < remaining.Count; i++)
                BeginConfirmedHandReorder(remaining[i], sequence, ordinal, i,
                    remainingFaces[i], remainingStarts[i], remainingMarked[i], remainingDisabled[i]);
            MotionStartedCount++;
            _graphic.SetVerticesDirty(); _handGraphic?.SetVerticesDirty(); _motionGraphic.SetVerticesDirty();
            return true;
        }

        public bool BeginConfirmedPublicCall(ulong sequence, uint ordinal, V3MotionKind kind, int screenSeat,
            int groupIndex, int calledSlot, IReadOnlyList<uint> tiles, IReadOnlyList<int> faces, V3MotionPose? calledStart, bool calledMarked,
            int sourceSeat = -1)
        {
            bool Reject(string reason) { ReportPublicCall(sequence, ordinal, screenSeat, "rejected", reason); return false; }
            if (_motionMode == V3MotionMode.Off || _graphic == null || _motionGraphic == null || _currentState == null ||
                !_currentState.IsPrivateAuthorized || !isActiveAndEnabled || screenSeat < 1 || screenSeat > 3 ||
                (kind != V3MotionKind.Chi && kind != V3MotionKind.Pon && kind != V3MotionKind.Kan) ||
                tiles.Count != (kind == V3MotionKind.Kan ? 4 : 3) || faces.Count != tiles.Count ||
                groupIndex < 0 || groupIndex >= _currentState.Public[screenSeat].Groups.Count || calledSlot < 0 || calledSlot >= tiles.Count ||
                (!calledStart.HasValue && (sourceSeat < 0 || sourceSeat > 3 || sourceSeat == screenSeat))) return Reject("view-or-input");
            V3Group group = _currentState.Public[screenSeat].Groups[groupIndex];
            if (group.Values.Length != tiles.Count || group.Called != calledSlot || new HashSet<uint>(tiles).Count != tiles.Count) return Reject("meld-mismatch");
            var ends = new V3MotionPose[tiles.Count];
            var starts = new V3MotionPose[tiles.Count];
            for (int i = 0; i < tiles.Count; i++)
            {
                if (tiles[i] > 135 || faces[i] < 0 || faces[i] > 36 || faces[i] != group.Values[i] || !_graphic.TryMeldFace(screenSeat, groupIndex, i, out ends[i])) return Reject("target-geometry");
            }
            if (_graphic.TryGetOpponentHandTableRect(screenSeat, out Rect hand))
                starts = V3PublicCallFormation.Starts(ends, calledSlot, screenSeat, new V3MotionPoint(hand.center.x, hand.center.y),
                    V3TableGraphic.TableDesignWidth, V3TableGraphic.TableDesignHeight);
            else
                for (int i = 0; i < tiles.Count; i++) starts[i] = PublicCallStart(ends[i], screenSeat, sourceSeat, i, calledSlot, calledStart);
            starts[calledSlot] = PublicCallStart(ends[calledSlot], screenSeat, sourceSeat, calledSlot, calledSlot, calledStart);
            bool independentDiscard = _motions.Tracks.Count > 0 && _motions.Tracks[0].Plan.Kind == V3MotionKind.Discard;
            if (independentDiscard) foreach (var track in _motions.Tracks)
                for (int i = 0; i < tiles.Count; i++) if (track.Plan.TileId == tiles[i]) independentDiscard = false;
            if (!_startingPendingPublicAction && V3ConfirmedQueueAdmission.MustWait(_anonymousKan != null || independentDiscard || _motions.Tracks.Count > 0, _doraFlipEnd != 0, _pendingPublicCalls.Count))
            {
                ulong lastSeq = _anonymousKan != null ? _anonymousKan.Sequence : _motions.Tracks.Count > 0 ? _motions.Tracks[0].Plan.EventSeq : 0;
                uint lastOrdinal = _anonymousKan != null ? _anonymousKan.Ordinal : _motions.Tracks.Count > 0 ? _motions.Tracks[0].Plan.EventOrdinal : 0;
                foreach (var pending in _pendingPublicCalls) { lastSeq = pending.Sequence; lastOrdinal = pending.Ordinal; }
                if (_pendingPublicCalls.Count >= 8 || sequence < lastSeq || (sequence == lastSeq && ordinal <= lastOrdinal) ||
                    _pendingPublicMelds.Contains((screenSeat, groupIndex))) return Reject("queue-coordinate-or-capacity");
                foreach (var track in _motions.Tracks)
                    for (int i = 0; i < tiles.Count; i++) if (track.Plan.TileId == tiles[i]) return Reject("active-entity-conflict");
                foreach (var pending in _pendingPublicCalls)
                    for (int i = 0; i < tiles.Count; i++)
                        for (int j = 0; j < pending.Tiles.Length; j++) if (pending.Tiles[j] == tiles[i]) return Reject("queued-entity-conflict");
                var queued = new PendingPublicCall { Sequence = sequence, Ordinal = ordinal, Kind = kind, Seat = screenSeat,
                    Group = groupIndex, Slot = calledSlot, Source = sourceSeat, Start = calledStart, Marked = calledMarked,
                    Tiles = new uint[tiles.Count], Faces = new int[faces.Count], Starts = starts };
                for (int i = 0; i < tiles.Count; i++) { queued.Tiles[i] = tiles[i]; queued.Faces[i] = faces[i]; }
                _pendingPublicCalls.Enqueue(queued); _pendingPublicMelds.Add((screenSeat, groupIndex));
                _motionRect = _graphic.rectTransform.rect; _motionGraphic.Model = _currentState;
                ReportPublicCall(sequence, ordinal, screenSeat, "queued");
                _graphic.SetVerticesDirty(); _motionGraphic.SetVerticesDirty();
                return true;
            }
            if (HasActiveMotion) FastForwardMotion();
            long now = (long)(Time.realtimeSinceStartupAsDouble * 1000.0);
            long duration = _motionMode == V3MotionMode.Reduced ? 80 : kind == V3MotionKind.Kan ? 280 : kind == V3MotionKind.Pon ? 260 : 240;
            for (int i = 0; i < tiles.Count; i++)
            {
                V3MotionPose end = ends[i];
                var plan = new V3MotionPlan(tiles[i], screenSeat, sequence, ordinal, starts[i], end, duration,
                    face: faces[i], marked: i == calledSlot && calledMarked, kind: kind, endMarked: group.Marked[i], meldGroup: groupIndex, meldSlot: i);
                if (!(i == 0 ? _motions.TryAdd(plan, now) : _motions.TryAddCompanion(plan, now)))
                {
                    if (i > 0) _motions.Cancel();
                    _graphic.SetVerticesDirty(); _motionGraphic.SetVerticesDirty();
                    return Reject("scheduler-rejected");
                }
            }
            if (calledStart.HasValue) _motionGraphic.HoldFirstHandoffFrame(tiles[calledSlot], sequence, ordinal);
            MotionStartedCount++; _motionRect = _graphic.rectTransform.rect;
            ReportPublicCall(sequence, ordinal, screenSeat, "started");
            _motionGraphic.Model = _currentState; _motionGraphic.MotionNow = now;
            _graphic.SetVerticesDirty(); _motionGraphic.SetVerticesDirty();
            return true;
        }

        private V3MotionPose PublicCallStart(V3MotionPose end, int screenSeat, int sourceSeat, int index, int calledSlot, V3MotionPose? calledStart)
        {
            if (index == calledSlot && calledStart.HasValue) return calledStart.Value;
            var corners = new[] { end.A, end.B, end.C, end.D, end.TopA, end.TopB, end.BottomC, end.BottomD, end.DepthA, end.DepthB };
            float minX = float.PositiveInfinity, maxX = float.NegativeInfinity, minY = float.PositiveInfinity, maxY = float.NegativeInfinity;
            foreach (var p in corners) { minX = Mathf.Min(minX, p.X); maxX = Mathf.Max(maxX, p.X); minY = Mathf.Min(minY, p.Y); maxY = Mathf.Max(maxY, p.Y); }
            Rect hand = default;
            bool hasHand = _graphic != null && _graphic.TryGetOpponentHandTableRect(screenSeat, out hand);
            Vector2 anchor = index == calledSlot
                ? sourceSeat == 0 ? new Vector2(540f, 580f) : sourceSeat == 1 ? new Vector2(20f, 300f) :
                  sourceSeat == 2 ? new Vector2(540f, 20f) : new Vector2(1060f, 300f)
                : hasHand ? hand.center : new Vector2(540f, 300f);
            Vector2 toward = anchor - new Vector2((minX + maxX) * .5f, (minY + maxY) * .5f);
            Vector2 delta = index != calledSlot && hasHand ? toward :
                toward.sqrMagnitude > 1f ? toward.normalized * Mathf.Min(100f, toward.magnitude) : Vector2.zero;
            float dx = Mathf.Clamp(delta.x, -minX, V3TableGraphic.TableDesignWidth - maxX);
            float dy = Mathf.Clamp(delta.y, -minY, V3TableGraphic.TableDesignHeight - maxY);
            V3MotionPoint Move(V3MotionPoint p) => new V3MotionPoint(p.X + dx, p.Y + dy);
            return new V3MotionPose(Move(end.A), Move(end.B), Move(end.C), Move(end.D), Move(end.TopA), Move(end.TopB),
                Move(end.BottomC), Move(end.BottomD), Move(end.DepthA), Move(end.DepthB));
        }

        public bool BeginConfirmedPublicClosedKan(ulong sequence, uint ordinal, int screenSeat, int groupIndex)
        {
            bool Reject(string reason) { ReportPublicCall(sequence, ordinal, screenSeat, "rejected", reason); return false; }
            if (_motionMode == V3MotionMode.Off || _graphic == null || _motionGraphic == null || _currentState == null ||
                !_currentState.IsPrivateAuthorized || !isActiveAndEnabled || screenSeat < 1 || screenSeat > 3 || sequence == 0 ||
                groupIndex < 0 || groupIndex >= _currentState.Public[screenSeat].Groups.Count) return Reject("view-or-input");
            V3Group group = _currentState.Public[screenSeat].Groups[groupIndex];
            if (group.Called != -1 || group.Values.Length != 4 || group.Added) return Reject("placeholder-mismatch");
            for (int i = 0; i < 4; i++) if (group.Values[i] != -1 || group.TileIds[i].HasValue) return Reject("placeholder-not-redacted");
            var starts = new V3MotionPose[4]; var ends = new V3MotionPose[4];
            for (int i = 0; i < 4; i++)
            {
                if (!_graphic.TryMeldFace(screenSeat, groupIndex, i, out ends[i])) return Reject("target-geometry");
            }
            if (_graphic.TryGetOpponentHandTableRect(screenSeat, out Rect hand))
                starts = V3PublicCallFormation.Starts(ends, -1, screenSeat, new V3MotionPoint(hand.center.x, hand.center.y),
                    V3TableGraphic.TableDesignWidth, V3TableGraphic.TableDesignHeight);
            else
                for (int i = 0; i < 4; i++) starts[i] = PublicCallStart(ends[i], screenSeat, -1, i, -1, null);
            if (!_startingPendingPublicAction && V3ConfirmedQueueAdmission.MustWait(_anonymousKan != null || (_motions.Tracks.Count > 0 &&
                (_motions.Tracks[0].Plan.MeldGroup >= 0 || _motions.Tracks[0].Plan.Kind == V3MotionKind.Discard)), _doraFlipEnd != 0, _pendingPublicCalls.Count))
            {
                ulong lastSeq = _anonymousKan != null ? _anonymousKan.Sequence : _motions.Tracks.Count > 0 ? _motions.Tracks[0].Plan.EventSeq : 0;
                uint lastOrdinal = _anonymousKan != null ? _anonymousKan.Ordinal : _motions.Tracks.Count > 0 ? _motions.Tracks[0].Plan.EventOrdinal : 0;
                foreach (var pending in _pendingPublicCalls) { lastSeq = pending.Sequence; lastOrdinal = pending.Ordinal; }
                if (_pendingPublicCalls.Count >= 8 || sequence < lastSeq || (sequence == lastSeq && ordinal <= lastOrdinal) ||
                    !_pendingPublicMelds.Add((screenSeat, groupIndex))) return Reject("queue-coordinate-or-capacity");
                _pendingPublicCalls.Enqueue(new PendingPublicCall { Sequence = sequence, Ordinal = ordinal, Seat = screenSeat, Group = groupIndex,
                    Anonymous = true, Starts = starts, Faces = new[] { -1, -1, -1, -1 } });
                _motionRect = _graphic.rectTransform.rect; _motionGraphic.Model = _currentState;
                ReportPublicCall(sequence, ordinal, screenSeat, "queued", "redacted");
                _graphic.SetVerticesDirty(); _motionGraphic.SetVerticesDirty(); return true;
            }
            if (HasActiveMotion) FastForwardMotion();
            long now = (long)(Time.realtimeSinceStartupAsDouble * 1000.0);
            _anonymousKan = new V3AnonymousKanMotion(screenSeat, groupIndex, sequence, ordinal, starts, ends, now,
                _motionMode == V3MotionMode.Reduced ? 80 : 280);
            _pendingPublicMelds.Add((screenSeat, groupIndex));
            _motionGraphic.AnonymousKan = _anonymousKan; _motionGraphic.Model = _currentState; _motionGraphic.MotionNow = now;
            _motionRect = _graphic.rectTransform.rect; MotionStartedCount++;
            ReportPublicCall(sequence, ordinal, screenSeat, "started", "redacted");
            _graphic.SetVerticesDirty(); _motionGraphic.SetVerticesDirty(); return true;
        }

        public bool BeginConfirmedAddedKan(ulong sequence, uint ordinal, int screenSeat, int groupIndex, uint tileId, int face,
            V3MotionPose? source, bool marked, IReadOnlyList<uint> remaining, IReadOnlyList<int> remainingFaces,
            IReadOnlyList<V3MotionPose> remainingStarts, IReadOnlyList<bool> remainingMarked, IReadOnlyList<bool> remainingDisabled,
            bool replacementPending = false)
        {
            if (_motionMode == V3MotionMode.Off || _graphic == null || _motionGraphic == null || _currentState == null ||
                !_currentState.IsPrivateAuthorized || !isActiveAndEnabled || screenSeat < 0 || screenSeat > 3 ||
                groupIndex < 0 || groupIndex >= _currentState.Public[screenSeat].Groups.Count || tileId > 135 || face < 0 || face > 36 ||
                remaining.Count != remainingFaces.Count || remaining.Count != remainingStarts.Count ||
                remaining.Count != remainingMarked.Count || remaining.Count != remainingDisabled.Count) return false;
            V3Group group = _currentState.Public[screenSeat].Groups[groupIndex];
            if (!group.Added || group.AddedValue != face || !_graphic.TryAddedKanFace(screenSeat, groupIndex, out V3MotionPose end)) return false;
            if (screenSeat == 0)
            {
                if (!source.HasValue || (replacementPending && _currentState.Drawn < 0) ||
                    !OwnRemainingMatches(_currentState, remaining, replacementPending)) return false;
                var ids = new HashSet<uint> { tileId };
                for (int i = 0; i < remaining.Count; i++)
                {
                    int targetFace = i < _currentState.Hand.Count ? _currentState.Hand[i] : _currentState.Drawn;
                    if (remaining[i] > 135 || !ids.Add(remaining[i]) || remainingFaces[i] != targetFace) return false;
                }
            }
            else if (remaining.Count != 0) return false;
            float dx = 0f, dy = 0f;
            if (!source.HasValue && screenSeat > 0)
            {
                var corners = new[] { end.A, end.B, end.C, end.D, end.TopA, end.TopB, end.BottomC, end.BottomD, end.DepthA, end.DepthB };
                float minX = float.PositiveInfinity, maxX = float.NegativeInfinity, minY = float.PositiveInfinity, maxY = float.NegativeInfinity;
                foreach (var p in corners) { minX = Mathf.Min(minX, p.X); maxX = Mathf.Max(maxX, p.X); minY = Mathf.Min(minY, p.Y); maxY = Mathf.Max(maxY, p.Y); }
                Vector2 anchor = _graphic.TryGetOpponentHandTableRect(screenSeat, out Rect hand) ? hand.center : new Vector2(540f, 300f);
                Vector2 delta = anchor - new Vector2((minX + maxX) * .5f, (minY + maxY) * .5f);
                dx = Mathf.Clamp(delta.x, -minX, V3TableGraphic.TableDesignWidth - maxX);
                dy = Mathf.Clamp(delta.y, -minY, V3TableGraphic.TableDesignHeight - maxY);
            }
            V3MotionPoint Move(V3MotionPoint p) => new V3MotionPoint(p.X + dx, p.Y + dy);
            V3MotionPose start = source ?? new V3MotionPose(Move(end.A), Move(end.B), Move(end.C), Move(end.D),
                Move(end.TopA), Move(end.TopB), Move(end.BottomC), Move(end.BottomD), Move(end.DepthA), Move(end.DepthB));
            if (!_startingPendingPublicAction && V3ConfirmedQueueAdmission.MustWait(_anonymousKan != null || _motions.Tracks.Count > 0, _doraFlipEnd != 0, _pendingPublicCalls.Count))
            {
                if (group.AddedTileId != tileId || _pendingPublicCalls.Count >= 8) return false;
                ulong lastSeq = _anonymousKan?.Sequence ?? 0; uint lastOrdinal = _anonymousKan?.Ordinal ?? 0;
                foreach (var track in _motions.Tracks)
                {
                    if (track.Plan.TileId == tileId) return false;
                    if (track.Plan.EventSeq > lastSeq || (track.Plan.EventSeq == lastSeq && track.Plan.EventOrdinal > lastOrdinal))
                    { lastSeq = track.Plan.EventSeq; lastOrdinal = track.Plan.EventOrdinal; }
                }
                foreach (var pending in _pendingPublicCalls)
                {
                    foreach (uint id in pending.Tiles) if (id == tileId) return false;
                    lastSeq = pending.Sequence; lastOrdinal = pending.Ordinal;
                }
                if (sequence < lastSeq || (sequence == lastSeq && ordinal <= lastOrdinal)) return false;
                _pendingPublicCalls.Enqueue(new PendingPublicCall { Sequence = sequence, Ordinal = ordinal, Seat = screenSeat,
                    Group = groupIndex, Slot = group.Values.Length, AddedKan = true, Kind = V3MotionKind.Kan,
                    Tiles = new[] { tileId }, Faces = new[] { face }, Start = start, Starts = new[] { start }, Marked = marked,
                    Remaining = new List<uint>(remaining).ToArray(), RemainingFaces = new List<int>(remainingFaces).ToArray(),
                    RemainingStarts = new List<V3MotionPose>(remainingStarts).ToArray(), RemainingMarks = new List<bool>(remainingMarked).ToArray(),
                    RemainingDisabled = new List<bool>(remainingDisabled).ToArray(), Replacement = replacementPending });
                _motionRect = _graphic.rectTransform.rect;
                _motionGraphic.Model = _currentState;
                _motionGraphic.MotionNow = (long)(Time.realtimeSinceStartupAsDouble * 1000.0);
                ReportPublicCall(sequence, ordinal, screenSeat, "queued", "added-kan");
                _graphic.SetVerticesDirty(); _motionGraphic.SetVerticesDirty(); return true;
            }
            if (!_startingPendingPublicAction) FastForwardMotion();
            long now = (long)(Time.realtimeSinceStartupAsDouble * 1000.0);
            var plan = new V3MotionPlan(tileId, screenSeat, sequence, ordinal, start, end,
                _motionMode == V3MotionMode.Reduced ? 80 : 180, face: face, marked: marked, kind: V3MotionKind.Kan,
                endMarked: group.AddedMarked, meldGroup: groupIndex, meldSlot: group.Values.Length, endSideways: true);
            if (!_motions.TryAdd(plan, now)) return false;
            _motionRect = _graphic.rectTransform.rect; _motionGraphic.Model = _currentState; _motionGraphic.MotionNow = now;
            if (screenSeat == 0)
                for (int i = 0; i < remaining.Count; i++)
                    BeginConfirmedHandReorder(remaining[i], sequence, ordinal, i, remainingFaces[i], remainingStarts[i], remainingMarked[i], remainingDisabled[i]);
            MotionStartedCount++; _graphic.SetVerticesDirty(); _handGraphic?.SetVerticesDirty(); _motionGraphic.SetVerticesDirty();
            ReportPublicCall(sequence, ordinal, screenSeat, "started", "added-kan");
            return true;
        }

        public bool BeginConfirmedRiichiStick(int screenSeat)
        {
            if (_motionMode != V3MotionMode.Normal || _graphic == null || _currentState == null ||
                !_currentState.IsPrivateAuthorized || !isActiveAndEnabled || screenSeat < 0 || screenSeat > 3 ||
                !_currentState.Public[screenSeat].Riichi) return false;
            long now = (long)(Time.realtimeSinceStartupAsDouble * 1000.0);
            _graphic.RiichiMovingSeat = screenSeat; _graphic.RiichiStickStart = now; _graphic.RiichiStickNow = now;
            _riichiStickEnd = now + 160; _graphic.SetVerticesDirty();
            return true;
        }

        public bool BeginConfirmedDoraReveal(int index)
        {
            if (_motionMode != V3MotionMode.Normal || _graphic == null || _currentState == null ||
                !_currentState.IsPrivateAuthorized || !isActiveAndEnabled || index < 0 || index >= _currentState.DoraIndicators.Count) return false;
            if (_doraFlipEnd != 0)
            {
                int last = _graphic.DoraFlipIndex;
                foreach (int pending in _pendingDoraFlips) last = pending;
                if (index != last + 1 || _pendingDoraFlips.Count >= V3DoraRules.MaxDoraIndicators) return false;
                _pendingDoraFlips.Enqueue(index); return true;
            }
            long now = (long)(Time.realtimeSinceStartupAsDouble * 1000.0);
            _doraFlipEnd = now + 160; SetDoraFlip(index, now, now); return true;
        }

        public bool BeginOrderedDoraReveal(ulong sequence, uint ordinal, int index)
        {
            if (_motionMode != V3MotionMode.Normal || _graphic == null || _motionGraphic == null || _currentState == null ||
                !_currentState.IsPrivateAuthorized || !isActiveAndEnabled || sequence == 0 || index < 0 || index >= _currentState.DoraIndicators.Count) return false;
            if (!_startingPendingPublicAction && V3ConfirmedQueueAdmission.MustWait(HasActiveMotion, _doraFlipEnd != 0, _pendingPublicCalls.Count))
            {
                ulong lastSeq = _anonymousKan?.Sequence ?? 0; uint lastOrdinal = _anonymousKan?.Ordinal ?? 0;
                foreach (var track in _motions.Tracks)
                    if (V3ConfirmedQueueAdmission.Compare(track.Plan.EventSeq, track.Plan.EventOrdinal, lastSeq, lastOrdinal) > 0)
                    { lastSeq = track.Plan.EventSeq; lastOrdinal = track.Plan.EventOrdinal; }
                foreach (var pending in _pendingPublicCalls) { lastSeq = pending.Sequence; lastOrdinal = pending.Ordinal; }
                if (_pendingPublicCalls.Count >= 8 || V3ConfirmedQueueAdmission.Compare(sequence, ordinal, lastSeq, lastOrdinal) <= 0) return false;
                _pendingPublicCalls.Enqueue(new PendingPublicCall { Dora = true, Sequence = sequence, Ordinal = ordinal, Seat = -1,
                    Group = -1, Slot = index, Faces = new[] { _currentState.DoraIndicators[index] } });
                ReportPublicCall(sequence, ordinal, -1, "queued", "dora");
                _motionRect = _graphic.rectTransform.rect; _motionGraphic.Model = _currentState;
                _graphic.SetVerticesDirty(); _handGraphic?.SetVerticesDirty(); _motionGraphic.SetVerticesDirty();
                return true;
            }
            if (!BeginConfirmedDoraReveal(index)) return false;
            _orderedDoraSequence = sequence; _orderedDoraOrdinal = ordinal;
            ReportPublicCall(sequence, ordinal, -1, "started", "dora");
            return true;
        }

        public bool BeginConfirmedWinHighlight(int winnerSeat, int sourceSeat, int riverIndex, bool tsumo, int ownSourceSlot = -1)
        {
            if (_motionMode == V3MotionMode.Off || _graphic == null || _motionGraphic == null || _currentState == null ||
                !_currentState.IsPrivateAuthorized || !isActiveAndEnabled || winnerSeat < 0 || winnerSeat > 3) return false;
            FastForwardMotion();
            V3MotionPose? source = null;
            if (sourceSeat == 0 && ownSourceSlot >= 0 && _graphic.TryOwnSlotFace(ownSourceSlot, out V3MotionPose own)) source = own;
            else if (sourceSeat >= 0 && sourceSeat < 4 && riverIndex >= 0 && _graphic.TryRiverFace(sourceSeat, riverIndex, out V3MotionPose river)) source = river;
            else if (tsumo && winnerSeat == 0 && _graphic.TryOwnDrawFace(out V3MotionPose drawn)) source = drawn;
            _graphic.WinningSeat = winnerSeat;
            _graphic.WinningSourceSeat = source.HasValue ? -1 : sourceSeat;
            _motionGraphic.WinningSource = source;
            _motionGraphic.Model = _currentState; _winHighlightEnd = (long)(Time.realtimeSinceStartupAsDouble * 1000.0) + 140;
            _graphic.SetVerticesDirty(); _motionGraphic.SetVerticesDirty(); return true;
        }

        private void ClearWinHighlight()
        {
            _winHighlightEnd = 0;
            if (_graphic != null) { _graphic.WinningSeat = -1; _graphic.WinningSourceSeat = -1; _graphic.SetVerticesDirty(); }
            if (_motionGraphic != null) { _motionGraphic.WinningSource = null; _motionGraphic.SetVerticesDirty(); }
        }

        private void SetDoraFlip(int index, long start, long now)
        {
            foreach (V3TableGraphic? graphic in new[] { _graphic, _handGraphic, _motionGraphic })
            {
                if (graphic == null) continue;
                graphic.DoraFlipIndex = index; graphic.DoraFlipStart = start; graphic.DoraFlipNow = now;
                graphic.SetVerticesDirty();
            }
        }

        public bool BeginConfirmedDiscard(uint tileId, ulong eventSeq, uint eventOrdinal, int face, V3MotionPose start, bool marked, bool startDisabled = false)
        {
            if (_currentState == null) return false;
            return BeginConfirmedOwnRiverMotion(tileId, eventSeq, eventOrdinal, face,
                _currentState.Public[0].River.Count - 1, start, marked, startDisabled: startDisabled);
        }

        public bool BeginOrderedOwnDiscard(uint tileId, ulong sequence, uint ordinal, int face, V3MotionPose start, bool marked, bool disabled,
            IReadOnlyList<uint> remaining, IReadOnlyList<V3MotionPose> remainingStarts, IReadOnlyList<bool> remainingMarks, IReadOnlyList<bool> remainingDisabled)
        {
            if (_currentState == null || !_currentState.IsPrivateAuthorized || _graphic == null || _motionGraphic == null || !isActiveAndEnabled ||
                _motionMode == V3MotionMode.Off || !_graphic.RenderOwnHand || remaining.Count != remainingStarts.Count || remaining.Count != remainingMarks.Count || remaining.Count != remainingDisabled.Count ||
                _currentState.HandTileIds.Count != _currentState.Hand.Count ||
                remaining.Count != _currentState.Hand.Count + (_currentState.DrawnTileId.HasValue ? 1 : 0)) return false;
            for (int i = 0; i < remaining.Count; i++)
                if ((i < _currentState.Hand.Count ? _currentState.HandTileIds[i] : _currentState.DrawnTileId) != remaining[i]) return false;
            int slot = _currentState.Public[0].River.Count - 1;
            if (slot < 0 || slot >= _currentState.Public[0].RiverTileIds.Count || _currentState.Public[0].RiverTileIds[slot] != tileId || _currentState.Public[0].River[slot] != face) return false;
            if (!_startingPendingPublicAction && V3ConfirmedQueueAdmission.MustWait(HasActiveMotion, _doraFlipEnd != 0, _pendingPublicCalls.Count))
            {
                ulong lastSeq = _anonymousKan?.Sequence ?? 0; uint lastOrdinal = _anonymousKan?.Ordinal ?? 0;
                foreach (var track in _motions.Tracks)
                {
                    if (track.Plan.TileId == tileId) return false;
                    if (V3ConfirmedQueueAdmission.Compare(track.Plan.EventSeq, track.Plan.EventOrdinal, lastSeq, lastOrdinal) > 0)
                    { lastSeq = track.Plan.EventSeq; lastOrdinal = track.Plan.EventOrdinal; }
                }
                foreach (var pending in _pendingPublicCalls)
                {
                    foreach (uint id in pending.Tiles) if (id == tileId) return false;
                    lastSeq = pending.Sequence; lastOrdinal = pending.Ordinal;
                }
                if (_pendingPublicCalls.Count >= 8 || V3ConfirmedQueueAdmission.Compare(sequence, ordinal, lastSeq, lastOrdinal) <= 0) return false;
                _pendingPublicCalls.Enqueue(new PendingPublicCall { OwnDiscard = true, Discard = true, Sequence = sequence, Ordinal = ordinal, Seat = 0,
                    Group = -1, Slot = slot, Tiles = new[] { tileId }, Faces = new[] { face }, Starts = new[] { start }, Start = start,
                    Marked = marked, EndMarked = slot < _currentState.Public[0].RiverMarked.Count && _currentState.Public[0].RiverMarked[slot], StartDisabled = disabled, Remaining = new List<uint>(remaining).ToArray(),
                    RemainingStarts = new List<V3MotionPose>(remainingStarts).ToArray(), RemainingMarks = new List<bool>(remainingMarks).ToArray(),
                    RemainingDisabled = new List<bool>(remainingDisabled).ToArray() });
                _motionRect = _graphic.rectTransform.rect; _motionGraphic.Model = _currentState;
                _graphic.SetVerticesDirty(); _handGraphic?.SetVerticesDirty(); _motionGraphic.SetVerticesDirty(); return true;
            }
            if (!BeginConfirmedDiscard(tileId, sequence, ordinal, face, start, marked, disabled)) return false;
            for (int i = 0; i < remaining.Count; i++)
                BeginConfirmedHandReorder(remaining[i], sequence, ordinal, i, i < _currentState.Hand.Count ? _currentState.Hand[i] : _currentState.Drawn, remainingStarts[i], remainingMarks[i], remainingDisabled[i]);
            return true;
        }

        public bool BeginConfirmedOwnRiverMotion(uint tileId, ulong eventSeq, uint eventOrdinal, int face,
            int index, V3MotionPose start, bool marked, long durationMilliseconds = 0, bool startDisabled = false)
        {
            long now = (long)(Time.realtimeSinceStartupAsDouble * 1000.0);
            if (!_startingPendingPublicAction) AdvanceMotions(now);
            if (_motionMode == V3MotionMode.Off || _graphic == null || _motionGraphic == null ||
                !isActiveAndEnabled || !_graphic.RenderOwnHand || _currentState == null || !_currentState.IsPrivateAuthorized) return false;
            if (durationMilliseconds < 0 || durationMilliseconds > 5000) return false;
            if (!_graphic.TryOwnRiverFace(index, out V3MotionPose end)) return false;
            if (face < 0 || _currentState.Public[0].River[index] != face) return false;
            var motion = new V3MotionPlan(tileId, 0, eventSeq, eventOrdinal,
                start, end, durationMilliseconds > 0 ? durationMilliseconds : _motionMode == V3MotionMode.Reduced ? 80 : 180, index, face,
                marked, endMarked: index < _currentState.Public[0].RiverMarked.Count && _currentState.Public[0].RiverMarked[index],
                startDisabled: startDisabled, endSideways: index == _currentState.Public[0].Marker - 1);
            if (!_motions.TryAdd(motion, now)) return false;
            ScheduleLandingFlash(end, now + motion.DurationMilliseconds);
            MotionStartedCount++;
            _motionRect = _graphic.rectTransform.rect;
            _graphic.SetVerticesDirty();
            _handGraphic?.SetVerticesDirty();
            _motionGraphic.Model = _currentState;
            _motionGraphic.MotionNow = now;
            _motionGraphic.SetVerticesDirty();
            return true;
        }

        public bool BeginConfirmedHandReorder(uint tileId, ulong eventSeq, uint eventOrdinal, int targetSlot,
            int face, V3MotionPose start, bool marked, bool disabled)
        {
            if (_graphic == null || _motionGraphic == null || _currentState == null ||
                !_currentState.IsPrivateAuthorized || _motions.Tracks.Count == 0 ||
                !TryCaptureOwnSlot(targetSlot, out V3MotionPose end, out bool endMarked, out _)) return false;
            if (Math.Abs(start.A.X - end.A.X) < .001f && Math.Abs(start.A.Y - end.A.Y) < .001f &&
                Math.Abs(start.C.X - end.C.X) < .001f && Math.Abs(start.C.Y - end.C.Y) < .001f) return false;
            long startTime = -1;
            foreach (V3MotionTrack track in _motions.Tracks)
                if ((track.Plan.Kind == V3MotionKind.Discard || track.Plan.Kind == V3MotionKind.Chi || track.Plan.Kind == V3MotionKind.Pon || track.Plan.Kind == V3MotionKind.Kan) && track.Plan.EventSeq == eventSeq && track.Plan.EventOrdinal == eventOrdinal)
                { startTime = track.StartedMilliseconds; break; }
            if (startTime < 0) return false;
            long duration = _motionMode == V3MotionMode.Reduced ? 80 : 250;
            var plan = new V3MotionPlan(tileId, 0, eventSeq, eventOrdinal, start, end, duration,
                targetSlot, face, marked, V3MotionKind.HandReorder, endMarked, disabled);
            if (!_motions.TryAddCompanion(plan, startTime)) return false;
            SyncOwnHandSlots(_currentState);
            _graphic.SetVerticesDirty();
            _handGraphic?.SetVerticesDirty();
            _motionGraphic.SetVerticesDirty();
            return true;
        }

        private bool BeginConsumedOwnDiscardReorder(PendingPublicCall pending)
        {
            if (_currentState == null || _graphic == null || _motionGraphic == null || !_currentState.IsPrivateAuthorized ||
                !OwnRemainingMatches(_currentState, pending.Remaining, false) || pending.Remaining.Length != pending.RemainingStarts.Length ||
                pending.Remaining.Length != pending.RemainingMarks.Length || pending.Remaining.Length != pending.RemainingDisabled.Length) return false;
            long now = (long)(Time.realtimeSinceStartupAsDouble * 1000.0);
            bool added = false;
            for (int i = 0; i < pending.Remaining.Length; i++)
            {
                if (!TryCaptureOwnSlot(i, out V3MotionPose end, out bool endMarked, out _)) return false;
                var start = pending.RemainingStarts[i];
                if (Math.Abs(start.A.X - end.A.X) < .001f && Math.Abs(start.A.Y - end.A.Y) < .001f &&
                    Math.Abs(start.C.X - end.C.X) < .001f && Math.Abs(start.C.Y - end.C.Y) < .001f) continue;
                int face = i < _currentState.Hand.Count ? _currentState.Hand[i] : _currentState.Drawn;
                var plan = new V3MotionPlan(pending.Remaining[i], 0, pending.Sequence, pending.Ordinal, start, end,
                    _motionMode == V3MotionMode.Reduced ? 80 : 250, i, face, pending.RemainingMarks[i],
                    V3MotionKind.HandReorder, endMarked, pending.RemainingDisabled[i]);
                if (!(added ? _motions.TryAddCompanion(plan, now) : _motions.TryAdd(plan, now)))
                { _motions.Cancel(); return false; }
                added = true;
            }
            if (added)
            {
                _motionGraphic.Model = _currentState; _motionGraphic.MotionNow = now;
                SyncOwnHandSlots(_currentState); _graphic.SetVerticesDirty(); _handGraphic?.SetVerticesDirty(); _motionGraphic.SetVerticesDirty();
            }
            return true;
        }

        public bool TryCaptureOpponentDraw(int screenSeat, out V3MotionPose pose)
        {
            pose = default;
            return _graphic != null && _currentState != null && _graphic.TryOpponentDrawFace(screenSeat, out pose);
        }

        public bool BeginConfirmedOpponentDiscard(uint tileId, ulong eventSeq, uint eventOrdinal, int screenSeat, int face,
            V3MotionPose? publicDrawStart = null)
        {
            bool Reject(string reason) { ReportPublicCall(eventSeq, eventOrdinal, screenSeat, "rejected", "discard-" + reason); return false; }
            long now = (long)(Time.realtimeSinceStartupAsDouble * 1000.0);
            if (!_startingPendingPublicAction) AdvanceMotions(now);
            if (screenSeat < 1 || screenSeat > 3 || _motionMode == V3MotionMode.Off || _graphic == null ||
                _motionGraphic == null || _currentState == null || !_currentState.IsPrivateAuthorized || !isActiveAndEnabled) return Reject("view-or-input");
            int index = _currentState.Public[screenSeat].River.Count - 1;
            if (index < 0 || _currentState.Public[screenSeat].River[index] != face ||
                !_graphic.TryRiverFace(screenSeat, index, out V3MotionPose end)) return Reject("target-geometry");
            if (_startingPendingPublicAction &&
                (index >= _currentState.Public[screenSeat].RiverTileIds.Count ||
                 _currentState.Public[screenSeat].RiverTileIds[index] != tileId)) return Reject("entity-mismatch");
            // The public stream does not identify an opponent hand slot. Use a generic seat-side origin.
            float dx = screenSeat == 1 ? -100f : screenSeat == 3 ? 100f : 0f;
            float dy = screenSeat == 2 ? -100f : 0f;
            V3MotionPoint Move(V3MotionPoint p) => new V3MotionPoint(p.X + dx, p.Y + dy);
            var start = publicDrawStart ?? new V3MotionPose(Move(end.A), Move(end.B), Move(end.C), Move(end.D),
                Move(end.TopA), Move(end.TopB), Move(end.BottomC), Move(end.BottomD), Move(end.DepthA), Move(end.DepthB));
            if (!_startingPendingPublicAction && V3ConfirmedQueueAdmission.MustWait(_anonymousKan != null ||
                (_motions.Tracks.Count > 0 && (_motions.Tracks[0].Plan.MeldGroup >= 0 ||
                 _motions.Tracks[0].Plan.Kind == V3MotionKind.Discard)), _doraFlipEnd != 0, _pendingPublicCalls.Count))
            {
                ulong lastSequence = _anonymousKan != null ? _anonymousKan.Sequence : _motions.Tracks.Count > 0 ? _motions.Tracks[0].Plan.EventSeq : 0;
                uint lastOrdinal = _anonymousKan != null ? _anonymousKan.Ordinal : _motions.Tracks.Count > 0 ? _motions.Tracks[0].Plan.EventOrdinal : 0;
                foreach (var pending in _pendingPublicCalls) { lastSequence = pending.Sequence; lastOrdinal = pending.Ordinal; }
                if (_pendingPublicCalls.Count >= 8 || eventSeq < lastSequence ||
                    (eventSeq == lastSequence && eventOrdinal <= lastOrdinal)) return Reject("queue-coordinate-or-capacity");
                foreach (var track in _motions.Tracks) if (track.Plan.TileId == tileId) return Reject("active-entity-conflict");
                foreach (var pending in _pendingPublicCalls) foreach (uint entity in pending.Tiles) if (entity == tileId) return Reject("queued-entity-conflict");
                _pendingPublicCalls.Enqueue(new PendingPublicCall { Sequence = eventSeq, Ordinal = eventOrdinal,
                    Kind = V3MotionKind.Discard, Discard = true, Seat = screenSeat, Group = -1, Slot = index,
                    Tiles = new[] { tileId }, Faces = new[] { face }, Starts = new[] { start }, Start = start,
                    Marked = index < _currentState.Public[screenSeat].RiverMarked.Count && _currentState.Public[screenSeat].RiverMarked[index] });
                _motionRect = _graphic.rectTransform.rect; _motionGraphic.Model = _currentState;
                _graphic.SetVerticesDirty(); _motionGraphic.SetVerticesDirty();
                ReportPublicCall(eventSeq, eventOrdinal, screenSeat, "queued", "discard");
                return true;
            }
            var plan = new V3MotionPlan(tileId, screenSeat, eventSeq, eventOrdinal, start, end,
                _motionMode == V3MotionMode.Reduced ? 80 : 180, index, face, false,
                endMarked: index < _currentState.Public[screenSeat].RiverMarked.Count && _currentState.Public[screenSeat].RiverMarked[index],
                endSideways: index == _currentState.Public[screenSeat].Marker - 1);
            if (!_motions.TryAdd(plan, now)) return Reject("scheduler-rejected");
            ScheduleLandingFlash(end, now + plan.DurationMilliseconds);
            MotionStartedCount++;
            ReportPublicCall(eventSeq, eventOrdinal, screenSeat, "started", "discard");
            _motionRect = _graphic.rectTransform.rect;
            _graphic.SetVerticesDirty();
            _handGraphic?.SetVerticesDirty();
            _motionGraphic.Model = _currentState;
            _motionGraphic.MotionNow = now;
            _motionGraphic.SetVerticesDirty();
            return true;
        }

        public bool BeginConfirmedOwnDraw(uint tileId, ulong eventSeq, uint eventOrdinal, int face, bool rinshan = false)
        {
            long now = (long)(Time.realtimeSinceStartupAsDouble * 1000.0);
            if (!_startingPendingPublicAction) AdvanceMotions(now);
            if (_motionMode == V3MotionMode.Off || _graphic == null || _motionGraphic == null ||
                _currentState == null || !_currentState.IsPrivateAuthorized || !_graphic.RenderOwnHand ||
                !isActiveAndEnabled || _currentState.Drawn != face ||
                !TryCaptureOwnDraw(out V3MotionPose end, out bool marked, out bool disabled)) return false;
            V3MotionPoint Move(V3MotionPoint p) => new V3MotionPoint(p.X + 20f, p.Y - 20f);
            var start = new V3MotionPose(Move(end.A), Move(end.B), Move(end.C), Move(end.D),
                Move(end.TopA), Move(end.TopB), Move(end.BottomC), Move(end.BottomD), Move(end.DepthA), Move(end.DepthB));
            bool priorPublic = V3ConfirmedQueueAdmission.MustWait(_anonymousKan != null, _doraFlipEnd != 0, _pendingPublicCalls.Count);
            foreach (var track in _motions.Tracks) if (track.Plan.ScreenSeat > 0) priorPublic = true;
            if (!_startingPendingPublicAction && priorPublic)
            {
                if (_currentState.DrawnTileId != tileId || _pendingPublicCalls.Count >= 8) return false;
                ulong lastSequence = _anonymousKan?.Sequence ?? 0;
                uint lastOrdinal = _anonymousKan?.Ordinal ?? 0;
                foreach (var track in _motions.Tracks)
                {
                    if (track.Plan.TileId == tileId) return false;
                    if (track.Plan.EventSeq > lastSequence || (track.Plan.EventSeq == lastSequence && track.Plan.EventOrdinal > lastOrdinal))
                    { lastSequence = track.Plan.EventSeq; lastOrdinal = track.Plan.EventOrdinal; }
                }
                foreach (var pending in _pendingPublicCalls)
                {
                    foreach (uint entity in pending.Tiles) if (entity == tileId) return false;
                    lastSequence = pending.Sequence; lastOrdinal = pending.Ordinal;
                }
                if (eventSeq < lastSequence || (eventSeq == lastSequence && eventOrdinal <= lastOrdinal)) return false;
                _pendingPublicCalls.Enqueue(new PendingPublicCall { Sequence = eventSeq, Ordinal = eventOrdinal,
                    Kind = rinshan ? V3MotionKind.RinshanDraw : V3MotionKind.Draw, OwnDraw = true, Seat = 0,
                    Group = -1, Slot = _currentState.Hand.Count, Tiles = new[] { tileId }, Faces = new[] { face } });
                _motionRect = _graphic.rectTransform.rect; _motionGraphic.Model = _currentState;
                _graphic.SetVerticesDirty(); _handGraphic?.SetVerticesDirty();
                return true;
            }
            var plan = new V3MotionPlan(tileId, 0, eventSeq, eventOrdinal, start, end,
                _motionMode == V3MotionMode.Reduced ? 80 : 140, _currentState.Hand.Count, face,
                marked, rinshan ? V3MotionKind.RinshanDraw : V3MotionKind.Draw, marked, disabled);
            long starts = now;
            if (rinshan && _pendingPublicCalls.Count == 0)
                foreach (var track in _motions.Tracks)
                    if (track.Plan.Kind == V3MotionKind.Kan && track.Plan.ScreenSeat == 0 &&
                        (track.Plan.EventSeq < eventSeq || (track.Plan.EventSeq == eventSeq && track.Plan.EventOrdinal < eventOrdinal)))
                        starts = Math.Max(starts, track.StartedMilliseconds + track.Plan.DurationMilliseconds);
            if (!_motions.TrySchedule(plan, now, starts)) return false;
            MotionStartedCount++;
            _motionRect = _graphic.rectTransform.rect;
            _graphic.SetVerticesDirty();
            _handGraphic?.SetVerticesDirty();
            _motionGraphic.Model = _currentState;
            _motionGraphic.MotionNow = now;
            _motionGraphic.SetVerticesDirty();
            SyncOwnHandSlots(_currentState);
            return true;
        }

        public bool BeginConfirmedSleeveDelivery(uint tileId, ulong eventSeq, int face, V3MotionPose start, bool rinshan)
        {
            if (_motionMode != V3MotionMode.Normal || _graphic == null || _motionGraphic == null || _currentState == null ||
                !_currentState.IsPrivateAuthorized || !isActiveAndEnabled || !_graphic.RenderOwnHand || HasActiveMotion ||
                _currentState.DrawnTileId != tileId || _currentState.Drawn != face ||
                !TryCaptureOwnDraw(out V3MotionPose end, out bool marked, out bool disabled)) return false;
            long now = (long)(Time.realtimeSinceStartupAsDouble * 1000.0);
            var plan = new V3MotionPlan(tileId, 0, eventSeq, 0, start, end, 200, _currentState.Hand.Count, face,
                marked, rinshan ? V3MotionKind.SleeveRinshan : V3MotionKind.SleeveDraw, marked, disabled);
            if (!_motions.TryAdd(plan, now)) return false;
            MotionStartedCount++;
            _motionRect = _graphic.rectTransform.rect;
            _graphic.MotionNow = now;
            if (_handGraphic != null) _handGraphic.MotionNow = now;
            _graphic.SetVerticesDirty(); _handGraphic?.SetVerticesDirty();
            _motionGraphic.Model = _currentState; _motionGraphic.MotionNow = now; _motionGraphic.SetVerticesDirty();
            SyncOwnHandSlots(_currentState);
            return true;
        }

        public bool BeginConfirmedBeamSwap(uint incoming, uint outgoing, ulong eventSeq, int targetSlot,
            int incomingFace, int outgoingFace, bool incomingWasVisible, V3MotionPose wallStart, V3MotionPose handStart, bool outgoingMarked,
            IReadOnlyList<uint>? after = null, IReadOnlyList<int>? previousSlots = null, IReadOnlyList<V3MotionPose>? beforePoses = null,
            IReadOnlyList<bool>? beforeMarked = null, IReadOnlyList<bool>? beforeDisabled = null, bool outgoingStillVisible = false)
        {
            _beamStartDiagnostic = 1;
            if (_motionMode != V3MotionMode.Normal || _graphic == null || _motionGraphic == null || _currentState == null ||
                !_currentState.IsPrivateAuthorized || !isActiveAndEnabled || !_graphic.RenderOwnHand || HasActiveMotion ||
                targetSlot < 0 || targetSlot >= _currentState.HandTileIds.Count || _currentState.HandTileIds[targetSlot] != incoming ||
                _currentState.Hand[targetSlot] != incomingFace || !TryCaptureOwnSlot(targetSlot, out V3MotionPose handEnd, out bool marked, out bool disabled)) return false;
            _beamStartDiagnostic = 2;
            long now = (long)(Time.realtimeSinceStartupAsDouble * 1000.0);
            var first = new V3MotionPlan(incoming, 0, eventSeq, 0, wallStart, handEnd, 240, targetSlot,
                incomingWasVisible ? incomingFace : -1, false, V3MotionKind.BeamIn, marked, disabled, endFace: incomingFace);
            var second = new V3MotionPlan(outgoing, 0, eventSeq, 0, handStart, wallStart, 240, targetSlot,
                outgoingFace, outgoingMarked, V3MotionKind.BeamOut, outgoingStillVisible, endFace: outgoingStillVisible ? outgoingFace : -1);
            if (!_motions.TryAdd(first, now)) return false;
            _beamStartDiagnostic = 3;
            if (!_motions.TryAddCompanion(second, now)) { FastForwardMotion(); return false; }
            _beamStartDiagnostic = 4;
            if (after != null || previousSlots != null || beforePoses != null || beforeMarked != null || beforeDisabled != null)
            {
                if (after == null || previousSlots == null || beforePoses == null || beforeMarked == null || beforeDisabled == null ||
                    after.Count != _currentState.Hand.Count || _currentState.HandTileIds.Count != after.Count || previousSlots.Count != after.Count ||
                    beforePoses.Count != after.Count || beforeMarked.Count != after.Count || beforeDisabled.Count != after.Count)
                { FastForwardMotion(); return false; }
                for (int i = 0; i < after.Count; i++)
                {
                    int source = previousSlots[i];
                    if (i == targetSlot) { if (source != -1) { FastForwardMotion(); return false; } continue; }
                    if (source < 0 || source >= beforePoses.Count || _currentState.HandTileIds[i] != after[i] ||
                        !TryCaptureOwnSlot(i, out V3MotionPose end, out bool slotMarked, out _)) { FastForwardMotion(); return false; }
                    V3MotionPose start = beforePoses[source];
                    if (Math.Abs(start.A.X - end.A.X) < .001f && Math.Abs(start.A.Y - end.A.Y) < .001f &&
                        Math.Abs(start.C.X - end.C.X) < .001f && Math.Abs(start.C.Y - end.C.Y) < .001f) continue;
                    var reorder = new V3MotionPlan(after[i], 0, eventSeq, 0, start, end, 240, i,
                        _currentState.Hand[i], beforeMarked[source], V3MotionKind.HandReorder, slotMarked, beforeDisabled[source]);
                    if (!_motions.TryAddCompanion(reorder, now)) { FastForwardMotion(); return false; }
                }
            }
            MotionStartedCount++;
            _beamStartDiagnostic = 5;
            _motionRect = _graphic.rectTransform.rect;
            _graphic.SetVerticesDirty(); _handGraphic?.SetVerticesDirty();
            _motionGraphic.Model = _currentState; _motionGraphic.MotionNow = now; _motionGraphic.SetVerticesDirty();
            SyncOwnHandSlots(_currentState);
            return true;
        }

        public bool BeginConfirmedPublicDraw(int screenSeat)
        {
            long now = (long)(Time.realtimeSinceStartupAsDouble * 1000.0);
            AdvanceMotions(now);
            if (_motionMode == V3MotionMode.Off || _graphic == null || _motionGraphic == null ||
                _currentState == null || !_currentState.IsPrivateAuthorized || !isActiveAndEnabled ||
                _publicDrawMotion != null || !_graphic.TryOpponentDrawFace(screenSeat, out V3MotionPose end)) return false;
            float dx = screenSeat == 1 ? -18f : screenSeat == 3 ? 18f : 0f;
            float dy = screenSeat == 2 ? -18f : 0f;
            V3MotionPoint Move(V3MotionPoint p) => new V3MotionPoint(p.X + dx, p.Y + dy);
            var start = new V3MotionPose(Move(end.A), Move(end.B), Move(end.C), Move(end.D),
                Move(end.TopA), Move(end.TopB), Move(end.BottomC), Move(end.BottomD), Move(end.DepthA), Move(end.DepthB));
            _publicDrawMotion = new V3PublicDrawMotion(screenSeat, start, end, now, _motionMode == V3MotionMode.Reduced ? 80 : 120);
            _motionGraphic.Perspective = _graphic.Perspective;
            _graphic.PublicDraw = _publicDrawMotion;
            _motionGraphic.PublicDraw = _publicDrawMotion;
            _motionGraphic.Model = _currentState;
            _motionGraphic.MotionNow = now;
            _motionRect = _graphic.rectTransform.rect;
            _graphic.SetVerticesDirty(); _motionGraphic.SetVerticesDirty();
            return true;
        }

        public void FastForwardMotion(string reason = "fast-forward")
        {
            _motionGraphic?.ClearHandoffFrames();
            if (PublicCallDiagnostic != null)
            {
                var interrupted = new HashSet<(ulong, uint, int)>();
                foreach (var track in _motions.Tracks)
                    if (track.Plan.ScreenSeat > 0 && (track.Plan.MeldGroup >= 0 || track.Plan.Kind == V3MotionKind.Discard) && interrupted.Add((track.Plan.EventSeq, track.Plan.EventOrdinal, track.Plan.ScreenSeat)))
                        ReportPublicCall(track.Plan.EventSeq, track.Plan.EventOrdinal, track.Plan.ScreenSeat, "interrupted", reason);
                if (_anonymousKan != null) ReportPublicCall(_anonymousKan.Sequence, _anonymousKan.Ordinal, _anonymousKan.ScreenSeat, "interrupted", reason);
                if (_orderedDoraSequence != 0) ReportPublicCall(_orderedDoraSequence, _orderedDoraOrdinal, -1, "interrupted", reason);
                foreach (var pending in _pendingPublicCalls) ReportPublicCall(pending.Sequence, pending.Ordinal, pending.Seat, "interrupted", reason);
            }
            bool hadAnonymousOrPending = _anonymousKan != null || _pendingPublicCalls.Count > 0;
            _pendingPublicCalls.Clear(); _pendingPublicMelds.Clear();
            _anonymousKan = null;
            if (_motionGraphic != null) _motionGraphic.AnonymousKan = null;
            bool hadOpening = _openingStarted >= 0;
            _openingStarted = -1;
            _openingEntities = null; _openingIndicators = null; _openingDrawn = null;
            if (_graphic != null) { _graphic.OpeningElapsed = -1; _graphic.OpeningDealer = -1; _graphic.OpeningSources = null; }
            if (_handGraphic != null) { _handGraphic.OpeningElapsed = -1; _handGraphic.OpeningDealer = -1; _handGraphic.OpeningSources = null; }
            if (_wallPassiveGroup != null && !_wallPassiveGroup.blocksRaycasts) CloseWallCore(false);
            FinishWallRevealImmediate();
            ClearWinHighlight();
            _riichiStickEnd = 0;
            _doraFlipEnd = 0; _orderedDoraSequence = 0; _orderedDoraOrdinal = 0; _pendingDoraFlips.Clear(); SetDoraFlip(-1, 0, 0);
            if (_graphic != null && _graphic.RiichiMovingSeat >= 0) { _graphic.RiichiMovingSeat = -1; _graphic.SetVerticesDirty(); }
            bool hadMotion = hadAnonymousOrPending || hadOpening || HasActiveMotion || _landingFlashEnd != 0;
            _motions.Cancel();
            _publicDrawMotion = null;
            _landingFlashStart = 0; _landingFlashEnd = 0;
            if (_motionGraphic != null) { _motionGraphic.LandingFlash = null; _motionGraphic.LandingFlashOpacity = 0; }
            if (_graphic != null) _graphic.PublicDraw = null;
            if (_motionGraphic != null) _motionGraphic.PublicDraw = null;
            if (_currentState != null)
                _selectionMotion.Retarget(_currentState.Selected, SelectionLiftFor(_currentState),
                    (long)(Time.realtimeSinceStartupAsDouble * 1000.0), 0);
            SetSelectionLayer(false);
            SyncOwnHandSlots(_currentState);
            if (_graphic != null && hadMotion)
            {
                _graphic.SetVerticesDirty();
                _handGraphic?.SetVerticesDirty();
            }
            if (_motionGraphic != null && hadMotion)
            {
                _motionGraphic.Model = new V3TableRenderState();
                _motionGraphic.SetVerticesDirty();
            }
        }

        public void ResetMotionContext(string reason = "context-reset")
        {
            FastForwardMotion(reason);
            _reportedPublicMesh.Clear();
            ClearDeclarations(resetCoordinate: true);
            _motions.Clear();
            _suppressBoardFlash = true;
            _remainingFlashUntil = 0;
        }

        private void AdvanceMotions(long now)
        {
            HashSet<(ulong seq, uint ordinal, int seat)>? completing = PublicCallDiagnostic == null ? null : new HashSet<(ulong, uint, int)>();
            if (completing != null) foreach (var track in _motions.Tracks)
                if (track.Plan.ScreenSeat > 0 && (track.Plan.MeldGroup >= 0 || track.Plan.Kind == V3MotionKind.Discard) && now >= track.StartedMilliseconds &&
                    now - track.StartedMilliseconds >= track.Plan.DurationMilliseconds)
                    completing.Add((track.Plan.EventSeq, track.Plan.EventOrdinal, track.Plan.ScreenSeat));
            bool removed = _motions.Advance(now);
            if (completing != null) foreach (var item in completing) ReportPublicCall(item.seq, item.ordinal, item.seat, "completed");
            if (_anonymousKan != null && !_anonymousKan.Active(now))
            {
                ReportPublicCall(_anonymousKan.Sequence, _anonymousKan.Ordinal, _anonymousKan.ScreenSeat, "completed", "redacted");
                _pendingPublicMelds.Remove((_anonymousKan.ScreenSeat, _anonymousKan.Group));
                _anonymousKan = null; if (_motionGraphic != null) _motionGraphic.AnonymousKan = null;
                removed = true;
            }
            while (_motions.Tracks.Count == 0 && _anonymousKan == null && _publicDrawMotion == null && _doraFlipEnd == 0 && _pendingPublicCalls.Count > 0)
            {
                var next = _pendingPublicCalls.Dequeue();
                if (!next.Discard && !next.OwnDraw && !next.AddedKan && !next.Dora) _pendingPublicMelds.Remove((next.Seat, next.Group));
                _startingPendingPublicAction = true;
                try
                {
                    if (next.ConsumedOwnDiscard)
                    {
                        if (!BeginConsumedOwnDiscardReorder(next))
                            ReportPublicCall(next.Sequence, next.Ordinal, 0, "rejected", "claimed-own-discard-reorder-inapplicable");
                    }
                    else if (next.OwnCall)
                    {
                        if (!BeginConfirmedOwnCall(next.Sequence, next.Ordinal, next.Kind, next.Group, next.Tiles, next.Faces, next.Starts, next.Marks,
                            next.Remaining, next.RemainingFaces, next.RemainingStarts, next.RemainingMarks, next.RemainingDisabled, next.Concealed, next.Replacement))
                            ReportPublicCall(next.Sequence, next.Ordinal, 0, "rejected", "queued-own-call-inapplicable");
                    }
                    else if (next.Dora)
                    {
                        if (!BeginOrderedDoraReveal(next.Sequence, next.Ordinal, next.Slot))
                            ReportPublicCall(next.Sequence, next.Ordinal, -1, "rejected", "queued-dora-inapplicable");
                    }
                    else if (next.AddedKan)
                    {
                        if (!BeginConfirmedAddedKan(next.Sequence, next.Ordinal, next.Seat, next.Group, next.Tiles[0], next.Faces[0], next.Start, next.Marked,
                            next.Remaining, next.RemainingFaces, next.RemainingStarts, next.RemainingMarks, next.RemainingDisabled, next.Replacement))
                            ReportPublicCall(next.Sequence, next.Ordinal, next.Seat, "rejected", "queued-added-kan-inapplicable");
                    }
                    else if (next.OwnDraw)
                        BeginConfirmedOwnDraw(next.Tiles[0], next.Sequence, next.Ordinal, next.Faces[0], next.Kind == V3MotionKind.RinshanDraw);
                    else if (next.OwnDiscard)
                    {
                        if (!BeginOrderedOwnDiscard(next.Tiles[0], next.Sequence, next.Ordinal, next.Faces[0], next.Start!.Value, next.Marked, next.StartDisabled,
                            next.Remaining, next.RemainingStarts, next.RemainingMarks, next.RemainingDisabled))
                            ReportPublicCall(next.Sequence, next.Ordinal, 0, "rejected", "queued-own-discard-inapplicable");
                    }
                    else if (next.Discard)
                        BeginConfirmedOpponentDiscard(next.Tiles[0], next.Sequence, next.Ordinal, next.Seat, next.Faces[0], next.Start);
                    else if (next.Anonymous) BeginConfirmedPublicClosedKan(next.Sequence, next.Ordinal, next.Seat, next.Group);
                    else BeginConfirmedPublicCall(next.Sequence, next.Ordinal, next.Kind, next.Seat, next.Group, next.Slot,
                        next.Tiles, next.Faces, next.Start, next.Marked, next.Source);
                }
                finally { _startingPendingPublicAction = false; }
                removed = true;
                if (_doraFlipEnd != 0) break;
            }
            if (_graphic != null) _graphic.MotionNow = now;
            if (_handGraphic != null) _handGraphic.MotionNow = now;
            if (_publicDrawMotion != null && !_publicDrawMotion.Active(now))
            {
                _publicDrawMotion = null;
                if (_graphic != null) _graphic.PublicDraw = null;
                if (_motionGraphic != null) _motionGraphic.PublicDraw = null;
                removed = true;
            }
            if (_motionGraphic != null)
            {
                _motionGraphic.MotionNow = now;
                if (removed)
                {
                    if (!HasActiveMotion && _pendingPublicCalls.Count == 0) _motionGraphic.Model = new V3TableRenderState();
                    _motionGraphic.SetVerticesDirty();
                }
            }
            if (removed && _graphic != null) { _graphic.SetVerticesDirty(); _handGraphic?.SetVerticesDirty(); }
        }

        private void Update()
        {
            if (_graphic == null || _motionGraphic == null) return;
            long now = (long)(Time.realtimeSinceStartupAsDouble * 1000.0);
            if (_openingStarted >= 0) SampleOpening(now);
            TickWallInput();
            TickWallReveal();
            TickWallDismiss();
            if (_markPulseIds.Count > 0 && (!_markExpiryFade || _markExpiryAnimating))
            {
                if (_graphic.rectTransform.rect != _markPulseRect)
                {
                    if (_markExpiryFade) { CompleteMarkExpiry(); _markPulseRect = _graphic.rectTransform.rect; }
                    else ClearMarkPulse();
                }
                long elapsed = now - _markPulseStart;
                if (_markExpiryFade && elapsed >= 150) CompleteMarkExpiry();
                else if (_markPulseIds.Count == 0 || elapsed < 0 || (!_markExpiryFade && elapsed >= 250)) ClearMarkPulse();
                else
                {
                    float alpha = _markExpiryFade ? 0f : elapsed < 100 ? elapsed / 100f : 1f - (elapsed - 100) / 150f;
                    float badgeAlpha = _markExpiryFade ? Mathf.Clamp01(1f - elapsed / 150f) : elapsed < 100 ? 0f : (elapsed - 100) / 150f;
                    _graphic.MarkPulseOpacity = alpha;
                    _graphic.MarkPulseBadgeOpacity = badgeAlpha;
                    if (_handGraphic != null) _handGraphic.MarkPulseOpacity = alpha;
                    if (_handGraphic != null) _handGraphic.MarkPulseBadgeOpacity = badgeAlpha;
                    if (_motionGraphic != null) _motionGraphic.MarkPulseOpacity = alpha;
                    if (_motionGraphic != null) _motionGraphic.MarkPulseBadgeOpacity = badgeAlpha;
                    if (_wallGrid != null) { _wallGrid.MarkPulseOpacity = alpha; _wallGrid.MarkPulseBadgeOpacity = badgeAlpha; _wallGrid.SetVerticesDirty(); }
                    _graphic.SetVerticesDirty(); _handGraphic?.SetVerticesDirty(); _motionGraphic?.SetVerticesDirty();
                    SyncOwnHandSlots(_currentState);
                    if (_markExpiryFade && _currentState != null) { SyncOwnSleevePocket(_currentState); SyncOpponentBubble(_currentState); }
                }
            }
            TickDeclarations(now);
            if (_winHighlightEnd != 0 && now >= _winHighlightEnd) ClearWinHighlight();
            if (_doraFlipEnd != 0)
            {
                if (now >= _doraFlipEnd)
                {
                    if (_orderedDoraSequence != 0) { ReportPublicCall(_orderedDoraSequence, _orderedDoraOrdinal, -1, "completed", "dora"); _orderedDoraSequence = 0; _orderedDoraOrdinal = 0; }
                    if (_pendingDoraFlips.Count > 0) { _doraFlipEnd = now + 160; SetDoraFlip(_pendingDoraFlips.Dequeue(), now, now); }
                    else { _doraFlipEnd = 0; SetDoraFlip(-1, 0, 0); }
                }
                else if (_graphic != null) SetDoraFlip(_graphic.DoraFlipIndex, _graphic.DoraFlipStart, now);
            }
            if (_riichiStickEnd != 0)
            {
                _graphic.RiichiStickNow = now;
                if (now >= _riichiStickEnd) { _riichiStickEnd = 0; _graphic.RiichiMovingSeat = -1; }
                _graphic.SetVerticesDirty();
            }
            if (_remainingFlashUntil != 0 && now >= _remainingFlashUntil)
            {
                _remainingFlashUntil = 0;
                if (_remainingLabel != null) _remainingLabel.color = CyanLabelColor;
            }
            if (_landingFlashEnd != 0)
            {
                if (now >= _landingFlashEnd)
                {
                    _landingFlashEnd = 0; _motionGraphic.LandingFlash = null;
                    _motionGraphic.LandingFlashOpacity = 0;
                }
                else _motionGraphic.LandingFlashOpacity = now < _landingFlashStart ? 0f :
                    1f - (float)(now - _landingFlashStart) / (_landingFlashEnd - _landingFlashStart);
                _motionGraphic.SetVerticesDirty();
            }
            bool wasSelecting = _selectionMotion.Active(_graphic.SelectionNow);
            if (wasSelecting && _graphic.rectTransform.rect != _selectionRect)
            {
                FastForwardMotion();
                wasSelecting = false;
            }
            _graphic.SelectionNow = now;
            if (_handGraphic != null) _handGraphic.SelectionNow = now;
            if (wasSelecting || _selectionMotion.Active(now))
            {
                _handGraphic?.SetVerticesDirty();
                SyncOwnHandSlots(_currentState);
            }
            if (wasSelecting && !_selectionMotion.Active(now)) SetSelectionLayer(false);
            if (HasActiveMotion || _pendingPublicCalls.Count > 0)
            {
                if (_graphic.rectTransform.rect != _motionRect) { FastForwardMotion("geometry-changed"); return; }
                AdvanceMotions(now);
                _motionGraphic.SetVerticesDirty();
                SyncOwnHandSlots(_currentState);
            }
        }

        private void OnDisable() { CancelWallDrag(); ClearTenpai(); ClearMarkPulse(); FastForwardMotion("view-disabled"); ClearDeclarations(resetCoordinate: true); }

        public void BeginConfirmedMarkPulse(IReadOnlyList<uint> ids)
        {
            ClearMarkPulse();
            if (_motionMode != V3MotionMode.Normal || _currentState == null || !_currentState.IsPrivateAuthorized || ids == null || (ids.Count != 3 && ids.Count != 4)) return;
            foreach (uint id in ids)
                if (id > 135 || !_markPulseIds.Add(id)) { ClearMarkPulse(); return; }
            var visible = new HashSet<uint>();
            for (int i = 0; i < _currentState.HandTileIds.Count && i < _currentState.HandMarked.Count; i++)
                if (_currentState.HandMarked[i]) visible.Add(_currentState.HandTileIds[i]);
            if (_currentState.DrawnMarked && _currentState.DrawnTileId.HasValue) visible.Add(_currentState.DrawnTileId.Value);
            if (!_markPulseIds.IsSubsetOf(visible)) { ClearMarkPulse(); return; }
            _markPulseStart = (long)(Time.realtimeSinceStartupAsDouble * 1000.0);
            _markPulseRect = _graphic.rectTransform.rect;
            _graphic.MarkPulseIds = _markPulseIds;
            _graphic.MarkPulseOpacity = 0f; _graphic.MarkPulseBadgeOpacity = 0f;
            if (_handGraphic != null) _handGraphic.MarkPulseIds = _markPulseIds;
            if (_motionGraphic != null) _motionGraphic.MarkPulseIds = _markPulseIds;
            if (_wallGrid != null) { _wallGrid.MarkPulseIds = _markPulseIds; _wallGrid.MarkPulseOpacity = 0f; _wallGrid.MarkPulseBadgeOpacity = 0f; _wallGrid.SetVerticesDirty(); }
            if (_handGraphic != null) { _handGraphic.MarkPulseOpacity = 0f; _handGraphic.MarkPulseBadgeOpacity = 0f; }
            if (_motionGraphic != null) { _motionGraphic.MarkPulseOpacity = 0f; _motionGraphic.MarkPulseBadgeOpacity = 0f; }
            SyncOwnHandSlots(_currentState);
            _graphic.SetVerticesDirty(); _handGraphic?.SetVerticesDirty(); _motionGraphic?.SetVerticesDirty();
        }

        /// <summary>Fades only still-authorized mark overlays at a proven settlement.</summary>
        public void BeginConfirmedMarkExpiry(IReadOnlyList<uint> ids, bool animate = true)
        {
            ClearMarkPulse();
            if (_currentState == null || !_currentState.IsPrivateAuthorized ||
                _graphic == null || ids == null || ids.Count == 0) return;
            foreach (uint id in ids)
                if (id > 135 || !_currentState.AuthorizedMarkedIds.Contains(id) || !_markPulseIds.Add(id)) { ClearMarkPulse(); return; }
            _markExpiryFade = true;
            bool animateExpiry = animate && _motionMode == V3MotionMode.Normal;
            _markExpiryAnimating = animateExpiry;
            _markPulseStart = (long)(Time.realtimeSinceStartupAsDouble * 1000.0) - (animateExpiry ? 0 : 150);
            _markPulseRect = _graphic.rectTransform.rect;
            float initialAlpha = animateExpiry ? 1f : 0f;
            _graphic.MarkPulseIds = _markPulseIds; _graphic.MarkPulseOpacity = 0f; _graphic.MarkPulseBadgeOpacity = initialAlpha;
            if (_handGraphic != null) { _handGraphic.MarkPulseIds = _markPulseIds; _handGraphic.MarkPulseOpacity = 0f; _handGraphic.MarkPulseBadgeOpacity = initialAlpha; }
            if (_motionGraphic != null) { _motionGraphic.MarkPulseIds = _markPulseIds; _motionGraphic.MarkPulseOpacity = 0f; _motionGraphic.MarkPulseBadgeOpacity = initialAlpha; }
            if (_wallGrid != null) { _wallGrid.MarkPulseIds = _markPulseIds; _wallGrid.MarkPulseOpacity = 0f; _wallGrid.MarkPulseBadgeOpacity = initialAlpha; _wallGrid.MarkExpiry = true; _wallGrid.SetVerticesDirty(); }
            SyncOwnHandSlots(_currentState);
            SyncOwnSleevePocket(_currentState); SyncOpponentBubble(_currentState);
            _graphic.SetVerticesDirty(); _handGraphic?.SetVerticesDirty(); _motionGraphic?.SetVerticesDirty();
        }

        private void CompleteMarkExpiry()
        {
            if (!_markExpiryAnimating && _graphic != null && _graphic.MarkPulseBadgeOpacity == 0f) return;
            _markExpiryAnimating = false;
            _markPulseStart = (long)(Time.realtimeSinceStartupAsDouble * 1000.0) - 150;
            if (_graphic != null) { _graphic.MarkPulseBadgeOpacity = 0f; _graphic.SetVerticesDirty(); }
            if (_handGraphic != null) { _handGraphic.MarkPulseBadgeOpacity = 0f; _handGraphic.SetVerticesDirty(); }
            if (_motionGraphic != null) { _motionGraphic.MarkPulseBadgeOpacity = 0f; _motionGraphic.SetVerticesDirty(); }
            if (_wallGrid != null) { _wallGrid.MarkPulseBadgeOpacity = 0f; _wallGrid.SetVerticesDirty(); }
            SyncOwnHandSlots(_currentState);
            if (_currentState != null) { SyncOwnSleevePocket(_currentState); SyncOpponentBubble(_currentState); }
        }

        private void ClearMarkPulse()
        {
            _markExpiryFade = false;
            _markExpiryAnimating = false;
            _markPulseIds.Clear();
            if (_graphic != null) { _graphic.MarkPulseIds = null; _graphic.MarkPulseOpacity = 0; _graphic.MarkPulseBadgeOpacity = 1f; _graphic.SetVerticesDirty(); }
            if (_handGraphic != null) { _handGraphic.MarkPulseIds = null; _handGraphic.MarkPulseOpacity = 0; _handGraphic.MarkPulseBadgeOpacity = 1f; _handGraphic.SetVerticesDirty(); }
            if (_motionGraphic != null) { _motionGraphic.MarkPulseIds = null; _motionGraphic.MarkPulseOpacity = 0; _motionGraphic.MarkPulseBadgeOpacity = 1f; _motionGraphic.SetVerticesDirty(); }
            if (_wallGrid != null) { _wallGrid.MarkPulseIds = null; _wallGrid.MarkPulseOpacity = 0; _wallGrid.MarkPulseBadgeOpacity = 1f; _wallGrid.MarkExpiry = false; _wallGrid.SetVerticesDirty(); }
            SyncOwnHandSlots(_currentState);
            if (_currentState != null) { SyncOwnSleevePocket(_currentState); SyncOpponentBubble(_currentState); }
        }

        public void CancelMarkPulse() => ClearMarkPulse();
        public void FinishMarkAnimation() { if (_markExpiryFade) CompleteMarkExpiry(); else ClearMarkPulse(); }

        private void ScheduleLandingFlash(V3MotionPose pose, long start)
        {
            if (_motionGraphic == null) return;
            _landingFlashStart = start;
            _landingFlashEnd = start + 140;
            _motionGraphic.LandingFlash = pose;
            _motionGraphic.LandingFlashOpacity = 0f;
        }

        private void SetSelectionLayer(bool active)
        {
            if (_graphic == null || _handGraphic == null) return;
            active = active && _graphic.RenderOwnHand && isActiveAndEnabled;
            if (_graphic.HideOwnHand == active && _handGraphic.RenderOwnHand == active) return;
            _graphic.HideOwnHand = active;
            _handGraphic.RenderOwnHand = active;
            _graphic.SetVerticesDirty();
            _handGraphic.SetVerticesDirty();
        }

        private float SelectionLiftFor(V3TableRenderState state)
        {
            if (_graphic == null || state.Skin.scales.Length == 0 || state.Skin.scales[0] <= 0f) return 0f;
            float lift = state.Public[0].River.Count >= 25 ? 9f : 25f;
            V3TableRenderState old = _graphic.Model;
            _graphic.Model = state;
            try
            {
                float handTop = V3TableGraphic.MapPoint(0, new Vector2(V3TableGraphic.OwnHandStartX, V3TableGraphic.OwnHandBaseY), state.Skin).y;
                for (int i = 0; i < state.Public[0].River.Count; i++)
                {
                    if (!_graphic.TryRiverFace(0, i, out V3MotionPose p)) continue;
                    float bottom = Mathf.Max(p.A.Y, p.B.Y, p.C.Y, p.D.Y, p.BottomC.Y, p.BottomD.Y, p.DepthA.Y, p.DepthB.Y);
                    lift = Mathf.Min(lift, Mathf.Max(0f, (handTop - bottom - 2.5f) / state.Skin.scales[0]));
                }
                return lift;
            }
            finally { _graphic.Model = old; }
        }

        public void SetRenderOwnHand(bool enabled)
        {
            if (_graphic == null) return;
            if (_graphic.RenderOwnHand == enabled) return;
            if (!enabled) FastForwardMotion();
            _graphic.RenderOwnHand = enabled;
            RefreshTenpaiVisibility();
            SetSelectionLayer(enabled && _selectionMotion.Active((long)(Time.realtimeSinceStartupAsDouble * 1000.0)));
            _graphic.SetVerticesDirty();
            SyncOwnHandSlots(_currentState);
            SyncOwnSleevePocket(_currentState);
        }

        public void ClearOwnHand()
        {
            ClearTenpai();
            ClearMarkPulse();
            FastForwardMotion();
            _selectionMotion.Clear();
            SetSelectionLayer(false);
            _handGraphic?.SetVerticesDirty();
            CloseWall();
            if (_wallToggle != null) _wallToggle.gameObject.SetActive(false);
            if (_wallIndicatorToggle != null) _wallIndicatorToggle.gameObject.SetActive(false);
            if (_currentState != null)
            {
                _currentState.IsPrivateAuthorized = false;
                _currentState.ViewerSeat = -1;
                _currentState.HasLocalWallPositions = false;
                _currentState.WallStartSlot = 0;
                _currentState.WallSpan = 0;
                _currentState.RinshanPointer = 0;
                _currentState.ReplacementCount = 0;
                _currentState.WallNextDrawSeat = -1;
                _currentState.WallSlots.Clear();
                _currentState.WallOfferId = string.Empty;
                _currentState.WallAuthorityKey = string.Empty;
                _currentState.WallSelectionKey = string.Empty;
                _currentState.WallSnapshotKey = string.Empty;
                _currentState.HasWallOffer = false;
                _currentState.WallProjectedDrawSeat = -1;
                _currentState.WallCanModeAction = false;
                _currentState.WallModeActionLabel = "暂不可换";
                _currentState.Hand.Clear();
                _currentState.HandTileIds.Clear();
                _currentState.OwnDiscardHistory.Clear();
                _currentState.ShowTenpai = _currentState.TenpaiPreview = _currentState.Furiten = false;
                _currentState.AuthorizedMarkedIds.Clear();
                _currentState.DrawnTileId = null;
                _currentState.HandDisabled.Clear();
                _currentState.HandMarked.Clear();
                _currentState.HandPreselected.Clear();
                _currentState.SleeveTiles.Clear();
                _currentState.SleeveTileIds.Clear();
                _currentState.SleeveTileMarked.Clear();
                _currentState.Drawn = -1;
                _currentState.DrawnDisabled = false;
                _currentState.DrawnMarked = false;
                _currentState.DrawnPreselected = false;
                _currentState.Selected = -1;
                for (int s = 0; s < _currentState.Public.Length; s++)
                {
                    V3PublicSeat seat = _currentState.Public[s];
                    seat.KnownHandSlotFaces.Clear(); seat.KnownHandTileIds.Clear(); seat.KnownHandFaces.Clear();
                    for (int i = 0; i < seat.RiverMarked.Count; i++) seat.RiverMarked[i] = false;
                    for (int i = 0; i < seat.Groups.Count; i++)
                    {
                        V3Group group = seat.Groups[i];
                        seat.Groups[i] = new V3Group(group.Values, group.Called, group.Added, group.AddedValue,
                            tileIds: group.TileIds, addedTileId: group.AddedTileId);
                    }
                }
                for (int i = 0; i < _currentState.DoraIndicatorsMarked.Count; i++) _currentState.DoraIndicatorsMarked[i] = false;
                if (_graphic != null)
                {
                    _graphic.Model = _currentState;
                    _graphic.SetVerticesDirty();
                }
            }
            if (_motionGraphic != null) { _motionGraphic.Model = new V3TableRenderState(); _motionGraphic.SetVerticesDirty(); }
            SyncOwnHandSlots(_currentState);
            SyncOwnSleevePocket(_currentState);
            SyncOpponentAnchors(_currentState);
        }

        public void Clear()
        {
            CloseWall();
            CloseOpponentBubble();
            var empty = new V3TableRenderState
            {
                HasBoardData = false,
                RoundName = "-",
                Skin = CloneAppearance(_defaultAppearance)
            };
            ApplyState(empty);
        }

        public void OpenOpponentBubble(int screenSeat)
        {
            if (screenSeat < 1 || screenSeat > 3) return;
            if (_currentState == null || !_currentState.HasBoardData || !_currentState.IsPrivateAuthorized)
            {
                CloseOpponentBubble();
                return;
            }
            if (_currentState.Public[screenSeat].KnownHandTileIds.Count == 0)
            {
                CloseOpponentBubble();
                return;
            }

            _openBubbleSeat = screenSeat;
            SyncOpponentBubble(_currentState);
        }

        public void CloseOpponentBubble()
        {
            _openBubbleSeat = -1;
            _visibleBubbleTileCount = 0;
            if (_opponentBubbleBackdropGo != null) _opponentBubbleBackdropGo.SetActive(false);
            if (_opponentBubbleRoot != null) _opponentBubbleRoot.gameObject.SetActive(false);
        }

        public void ToggleOpponentBubble(int screenSeat)
        {
            if (screenSeat < 1 || screenSeat > 3) return;
            if (_openBubbleSeat == screenSeat && IsOpponentBubbleOpen)
            {
                CloseOpponentBubble();
            }
            else
            {
                OpenOpponentBubble(screenSeat);
            }
        }

        private void CreateOwnHandSlots(TMP_FontAsset? font)
        {
            var rootGo = new GameObject("V3OwnHandSlots", typeof(RectTransform));
            rootGo.transform.SetParent(transform, false);
            _ownHandSlotsRoot = (RectTransform)rootGo.transform;
            Stretch(_ownHandSlotsRoot);

            for (int i = 0; i < MaxOwnTileSlots; i++)
            {
                int slotIndex = i;
                var slotGo = new GameObject($"V3OwnTileSlot_{i}", typeof(RectTransform), typeof(Image), typeof(Button), typeof(UiPointerLifecycleTrigger), typeof(V3OwnTileSlotHitTarget));
                slotGo.transform.SetParent(_ownHandSlotsRoot, false);
                var hitImg = slotGo.GetComponent<Image>();
                hitImg.color = Color.clear;
                hitImg.raycastTarget = true;

                var hitFilter = slotGo.GetComponent<V3OwnTileSlotHitTarget>();
                if (_graphic != null)
                {
                    hitFilter.Configure(_graphic, slotIndex, this);
                }

                var btn = slotGo.GetComponent<Button>();
                btn.transition = Selectable.Transition.None;
                btn.navigation = new Navigation { mode = Navigation.Mode.None };
                btn.onClick.AddListener(() => OwnTileSlotClicked?.Invoke(slotIndex));

                var badgeGo = new GameObject("V3OwnTileMarkBadge", typeof(RectTransform), typeof(Image));
                badgeGo.transform.SetParent(slotGo.transform, false);
                var badgeRect = (RectTransform)badgeGo.transform;
                badgeRect.anchorMin = new Vector2(0.03f, 0.04f);
                badgeRect.anchorMax = new Vector2(0.35f, 0.30f);
                badgeRect.offsetMin = Vector2.zero;
                badgeRect.offsetMax = Vector2.zero;
                var badgeImg = badgeGo.GetComponent<Image>();
                badgeImg.color = GoldBadgeColor;
                badgeImg.raycastTarget = false;
                _ownSlotBadgeImages[i] = badgeImg;

                if (font != null)
                {
                    var starGo = new GameObject("Star");
                    starGo.SetActive(false);
                    starGo.transform.SetParent(badgeGo.transform, false);
                    Stretch(starGo.AddComponent<RectTransform>());
                    var starTxt = starGo.AddComponent<TextMeshProUGUI>();
                    starTxt.font = font;
                    starTxt.text = "汗";
                    starTxt.fontSize = 11f;
                    starTxt.textWrappingMode = TextWrappingModes.NoWrap;
                    starTxt.fontStyle = FontStyles.Bold;
                    starTxt.alignment = TextAlignmentOptions.Center;
                    starTxt.color = new Color(0.12f, 0.08f, 0.02f, 1f);
                    starTxt.raycastTarget = false;
                    starGo.SetActive(true);
                    _ownSlotBadgeTexts[i] = starTxt;
                }

                badgeGo.SetActive(false);
                slotGo.SetActive(false);
                _ownSlotButtons[i] = btn;
                _ownSlotMarkBadges[i] = badgeGo;
            }
        }

        private void SyncOwnHandSlots(V3TableRenderState? state)
        {
            if (_ownHandSlotsRoot == null) return;

            bool showSlots = _graphic != null &&
                             _graphic.RenderOwnHand &&
                             state != null &&
                             state.HasBoardData &&
                             (state.Hand.Count > 0 || state.Drawn >= 0);

            _ownHandSlotsRoot.gameObject.SetActive(showSlots);
            if (!showSlots || _graphic == null || state == null)
            {
                for (int i = 0; i < _ownSlotButtons.Length; i++)
                {
                    if (_ownSlotButtons[i] != null)
                    {
                        _ownSlotButtons[i]!.interactable = false;
                        _ownSlotButtons[i]!.gameObject.SetActive(false);
                    }
                    if (_ownSlotMarkBadges[i] != null) _ownSlotMarkBadges[i]!.SetActive(false);
                }
                return;
            }

            int handCount = state.Hand.Count;
            int totalSlots = Mathf.Min(MaxOwnTileSlots, handCount + (state.Drawn >= 0 ? 1 : 0));
            for (int i = 0; i < _ownSlotButtons.Length; i++)
            {
                Button? btn = _ownSlotButtons[i];
                GameObject? badge = _ownSlotMarkBadges[i];
                if (btn == null) continue;

                if (i < totalSlots && _graphic.TryGetOwnTileNormalizedAnchors(i, out Vector2 anchorMin, out Vector2 anchorMax))
                {
                    var rt = (RectTransform)btn.transform;
                    rt.anchorMin = anchorMin;
                    rt.anchorMax = anchorMax;
                    rt.offsetMin = Vector2.zero;
                    rt.offsetMax = Vector2.zero;
                    bool disabled = i < handCount
                        ? (i < state.HandDisabled.Count && state.HandDisabled[i])
                        : state.DrawnDisabled;
                    btn.gameObject.SetActive(true);
                    btn.interactable = !disabled && _openingStarted < 0;
                    if (badge != null)
                    {
                        bool marked = i < handCount
                            ? (i < state.HandMarked.Count && state.HandMarked[i])
                            : state.DrawnMarked;
                        bool preselected = i < handCount
                            ? (i < state.HandPreselected.Count && state.HandPreselected[i])
                            : state.DrawnPreselected;
                        badge.SetActive(i != _dragSlot && _openingStarted < 0 && (marked || preselected));
                        if (marked || preselected)
                        {
                            uint? id = i < handCount && i < state.HandTileIds.Count ? state.HandTileIds[i] :
                                i == handCount ? state.DrawnTileId : null;
                            float opacity = !preselected && id.HasValue && _markPulseIds.Contains(id.Value) && _graphic != null
                                ? _graphic.MarkPulseBadgeOpacity : 1f;
                            Image? badgeImg = _ownSlotBadgeImages[i];
                            if (badgeImg != null)
                            {
                                badgeImg.color = preselected ? CyanBadgeColor : GoldBadgeColor;
                                Color color = badgeImg.color; color.a *= opacity; badgeImg.color = color;
                            }
                            TextMeshProUGUI? badgeTxt = _ownSlotBadgeTexts[i];
                            if (badgeTxt != null)
                            {
                                badgeTxt.text = preselected ? "选" : id.HasValue && state.MarkRounds.TryGetValue(id.Value, out int left) ? left.ToString() : "汗";
                                badgeTxt.color = preselected
                                    ? new Color(0.04f, 0.14f, 0.18f, 1f)
                                    : new Color(0.12f, 0.08f, 0.02f, 1f);
                                Color color = badgeTxt.color; color.a *= opacity; badgeTxt.color = color;
                            }
                        }
                    }
                }
                else
                {
                    btn.gameObject.SetActive(false);
                    if (badge != null) badge.SetActive(false);
                }
            }
        }

        public void PositionCompassLabels()
        {
            if (_graphic == null) return;
            Rect r = _graphic.rectTransform.rect;
            float w = r.width > 1f ? r.width : DesignViewport.DesignWidth;
            float h = r.height > 1f ? r.height : DesignViewport.DesignHeight;

            void Place(TextMeshProUGUI? label, Vector2 at)
            {
                if (label == null) return;
                label.rectTransform.anchoredPosition = new Vector2(at.x * w / 1080f, -at.y * h / 600f);
            }

            for (int s = 0; s < 4; s++)
            {
                Place(_windLabels[s], _graphic.WindPoint(s));
            }
            Place(_roundLabel, _graphic.DialPoint(0f, -16f));
            Place(_remainingLabel, _graphic.DialPoint(0f, 1f));
            Place(_riichiSticksLabel, _graphic.DialPoint(-13f, 18f));
            Place(_honbaLabel, _graphic.DialPoint(34f, 18f));
        }

        private TextMeshProUGUI CreateCompassLabel(string name, TMP_FontAsset? font, float fontSize, Color color, int seat)
        {
            var go = new GameObject(name);
            go.SetActive(false);
            go.AddComponent<RectTransform>();
            go.transform.SetParent(transform, false);
            var rt = (RectTransform)go.transform;
            rt.anchorMin = rt.anchorMax = new Vector2(0f, 1f);
            rt.pivot = new Vector2(0.5f, 0.5f);
            rt.sizeDelta = new Vector2(120f, 32f);
            rt.localRotation = Quaternion.Euler(0f, 0f, -90f * seat);

            var tmp = go.AddComponent<TextMeshProUGUI>();
            if (font != null) tmp.font = font;
            tmp.fontSize = fontSize;
            tmp.fontStyle = FontStyles.Bold;
            tmp.color = color;
            tmp.alignment = TextAlignmentOptions.Center;
            tmp.enableWordWrapping = false;
            tmp.overflowMode = TextOverflowModes.Overflow;
            tmp.raycastTarget = false;
            go.SetActive(true);
            return tmp;
        }

        private void CreateOpponentBubbleBackdrop()
        {
            var backdropGo = new GameObject("V3OpponentBubbleBackdrop", typeof(RectTransform), typeof(Image), typeof(Button));
            backdropGo.transform.SetParent(transform, false);
            Stretch((RectTransform)backdropGo.transform);
            var img = backdropGo.GetComponent<Image>();
            img.color = Color.clear;
            img.raycastTarget = true;
            var btn = backdropGo.GetComponent<Button>();
            btn.transition = Selectable.Transition.None;
            btn.navigation = new Navigation { mode = Navigation.Mode.None };
            btn.onClick.AddListener(CloseOpponentBubble);
            backdropGo.SetActive(false);
            _opponentBubbleBackdropGo = backdropGo;
        }

        private void CreateOpponentAnchors()
        {
            var rootGo = new GameObject("V3OpponentAnchors", typeof(RectTransform));
            rootGo.transform.SetParent(transform, false);
            _opponentAnchorsRoot = (RectTransform)rootGo.transform;
            Stretch(_opponentAnchorsRoot);

            for (int s = 1; s <= 3; s++)
            {
                int seat = s;
                var anchorGo = new GameObject($"V3OpponentAnchor_{s}", typeof(RectTransform), typeof(Image), typeof(Button), typeof(V3OpponentAnchorHitTarget));
                anchorGo.transform.SetParent(_opponentAnchorsRoot, false);
                Stretch((RectTransform)anchorGo.transform);

                var hitImg = anchorGo.GetComponent<Image>();
                hitImg.color = Color.clear;
                hitImg.raycastTarget = true;

                var filter = anchorGo.GetComponent<V3OpponentAnchorHitTarget>();
                if (_graphic != null)
                {
                    filter.Configure(_graphic, seat);
                }

                var btn = anchorGo.GetComponent<Button>();
                btn.transition = Selectable.Transition.None;
                btn.navigation = new Navigation { mode = Navigation.Mode.None };
                btn.onClick.AddListener(() =>
                {
                    ToggleOpponentBubble(seat);
                    OpponentAnchorClicked?.Invoke(seat);
                });

                anchorGo.SetActive(false);
                _opponentAnchorButtons[s] = btn;
            }
        }

        private void CreateOwnSleevePocket(TMP_FontAsset? font)
        {
            var rootGo = new GameObject("V3OwnSleevePocket", typeof(RectTransform), typeof(Image));
            rootGo.transform.SetParent(transform, false);
            var rt = (RectTransform)rootGo.transform;
            rt.anchorMin = rt.anchorMax = new Vector2(0f, 0f);
            rt.pivot = new Vector2(0f, 0f);
            rt.anchoredPosition = new Vector2(10f, 64f);
            rt.sizeDelta = new Vector2(104f, 76f);
            _ownSleevePocketRoot = rt;

            var bg = rootGo.GetComponent<Image>();
            bg.color = new Color(0.05f, 0.14f, 0.20f, 0.90f);
            bg.raycastTarget = true;

            var borderGo = new GameObject("V3OwnSleeveBorder", typeof(RectTransform), typeof(Image));
            borderGo.transform.SetParent(rootGo.transform, false);
            var borderRt = (RectTransform)borderGo.transform;
            borderRt.anchorMin = new Vector2(0f, 1f);
            borderRt.anchorMax = new Vector2(1f, 1f);
            borderRt.pivot = new Vector2(0.5f, 1f);
            borderRt.anchoredPosition = Vector2.zero;
            borderRt.sizeDelta = new Vector2(0f, 2f);
            var borderImg = borderGo.GetComponent<Image>();
            borderImg.color = new Color(0.28f, 0.78f, 0.88f, 0.90f);
            borderImg.raycastTarget = false;

            if (font != null)
            {
                var hdrGo = new GameObject("Header");
                hdrGo.SetActive(false);
                hdrGo.transform.SetParent(rootGo.transform, false);
                var hdrRt = hdrGo.AddComponent<RectTransform>();
                hdrRt.anchorMin = new Vector2(0f, 1f);
                hdrRt.anchorMax = new Vector2(1f, 1f);
                hdrRt.pivot = new Vector2(0.5f, 1f);
                hdrRt.anchoredPosition = new Vector2(0f, -3f);
                hdrRt.sizeDelta = new Vector2(-8f, 18f);
                _ownSleeveHeaderText = hdrGo.AddComponent<TextMeshProUGUI>();
                _ownSleeveHeaderText.font = font;
                _ownSleeveHeaderText.fontSize = 11f;
                _ownSleeveHeaderText.enableAutoSizing = true;
                _ownSleeveHeaderText.fontSizeMin = 8.5f;
                _ownSleeveHeaderText.fontSizeMax = 11f;
                _ownSleeveHeaderText.textWrappingMode = TextWrappingModes.NoWrap;
                _ownSleeveHeaderText.overflowMode = TextOverflowModes.Overflow;
                _ownSleeveHeaderText.fontStyle = FontStyles.Bold;
                _ownSleeveHeaderText.color = CyanLabelColor;
                _ownSleeveHeaderText.alignment = TextAlignmentOptions.Left;
                _ownSleeveHeaderText.text = "袖牌 (非手牌)";
                _ownSleeveHeaderText.raycastTarget = false;
                hdrGo.SetActive(true);
            }

            for (int i = 0; i < MaxOwnSleeveTiles; i++)
            {
                var (cardGo, faceImg, fallbackTxt, markBadge) = CreateTileCard($"V3OwnSleeveTile_{i}", rootGo.transform, font, new Vector2(26f, 36f));
                var cardRt = (RectTransform)cardGo.transform;
                cardRt.anchorMin = cardRt.anchorMax = new Vector2(0f, 0f);
                cardRt.pivot = new Vector2(0f, 0f);
                cardRt.anchoredPosition = new Vector2(8f + i * 30f, 10f);
                cardGo.SetActive(false);
                _ownSleeveCardRoots[i] = cardGo;
                _ownSleeveFaceImages[i] = faceImg;
                _ownSleeveFallbackTexts[i] = fallbackTxt;
                _ownSleeveMarkBadges[i] = markBadge;
            }

            rootGo.SetActive(false);
        }

        private void CreateOpponentBubble(TMP_FontAsset? font)
        {
            var rootGo = new GameObject("V3OpponentBubble", typeof(RectTransform), typeof(Image));
            rootGo.transform.SetParent(transform, false);
            var rt = (RectTransform)rootGo.transform;
            rt.anchorMin = rt.anchorMax = new Vector2(0.5f, 0.5f);
            rt.pivot = new Vector2(0.5f, 0.5f);
            rt.sizeDelta = new Vector2(200f, 84f);
            _opponentBubbleRoot = rt;

            var bg = rootGo.GetComponent<Image>();
            bg.color = new Color(0.05f, 0.13f, 0.20f, 0.96f);
            bg.raycastTarget = true;

            var topBar = new GameObject("TopAccent", typeof(RectTransform), typeof(Image));
            topBar.transform.SetParent(rootGo.transform, false);
            var topRt = (RectTransform)topBar.transform;
            topRt.anchorMin = new Vector2(0f, 1f);
            topRt.anchorMax = new Vector2(1f, 1f);
            topRt.pivot = new Vector2(0.5f, 1f);
            topRt.anchoredPosition = Vector2.zero;
            topRt.sizeDelta = new Vector2(0f, 3f);
            var topImg = topBar.GetComponent<Image>();
            topImg.color = GoldBadgeColor;
            topImg.raycastTarget = false;

            if (font != null)
            {
                var titleGo = new GameObject("Title");
                titleGo.SetActive(false);
                titleGo.transform.SetParent(rootGo.transform, false);
                var titleRt = titleGo.AddComponent<RectTransform>();
                titleRt.anchorMin = new Vector2(0f, 1f);
                titleRt.anchorMax = new Vector2(1f, 1f);
                titleRt.pivot = new Vector2(0f, 1f);
                titleRt.anchoredPosition = new Vector2(10f, -6f);
                titleRt.sizeDelta = new Vector2(-42f, 20f);
                _opponentBubbleTitle = titleGo.AddComponent<TextMeshProUGUI>();
                _opponentBubbleTitle.font = font;
                _opponentBubbleTitle.fontSize = 13f;
                _opponentBubbleTitle.enableAutoSizing = true;
                _opponentBubbleTitle.fontSizeMin = 9.5f;
                _opponentBubbleTitle.fontSizeMax = 13f;
                _opponentBubbleTitle.textWrappingMode = TextWrappingModes.NoWrap;
                _opponentBubbleTitle.overflowMode = TextOverflowModes.Overflow;
                _opponentBubbleTitle.fontStyle = FontStyles.Bold;
                _opponentBubbleTitle.color = new Color(1f, 0.90f, 0.54f, 1f);
                _opponentBubbleTitle.alignment = TextAlignmentOptions.Left;
                _opponentBubbleTitle.raycastTarget = false;
                titleGo.SetActive(true);
            }

            var closeGo = new GameObject("V3OpponentBubbleCloseButton", typeof(RectTransform), typeof(Image), typeof(Button));
            closeGo.transform.SetParent(rootGo.transform, false);
            var closeRt = (RectTransform)closeGo.transform;
            closeRt.anchorMin = closeRt.anchorMax = new Vector2(1f, 1f);
            closeRt.pivot = new Vector2(1f, 1f);
            closeRt.anchoredPosition = new Vector2(-6f, -5f);
            closeRt.sizeDelta = new Vector2(20f, 20f);
            var closeImg = closeGo.GetComponent<Image>();
            closeImg.color = new Color(0.22f, 0.34f, 0.42f, 0.85f);
            closeImg.raycastTarget = true;
            _opponentBubbleCloseButton = closeGo.GetComponent<Button>();
            _opponentBubbleCloseButton.transition = Selectable.Transition.ColorTint;
            _opponentBubbleCloseButton.onClick.AddListener(CloseOpponentBubble);
            if (font != null)
            {
                var xGo = new GameObject("Label");
                xGo.SetActive(false);
                xGo.transform.SetParent(closeGo.transform, false);
                Stretch(xGo.AddComponent<RectTransform>());
                var xTxt = xGo.AddComponent<TextMeshProUGUI>();
                xTxt.font = font;
                xTxt.text = "X";
                xTxt.fontSize = 12f;
                xTxt.textWrappingMode = TextWrappingModes.NoWrap;
                xTxt.fontStyle = FontStyles.Bold;
                xTxt.color = Color.white;
                xTxt.alignment = TextAlignmentOptions.Center;
                xTxt.raycastTarget = false;
                xGo.SetActive(true);
            }

            for (int i = 0; i < MaxOpponentBubbleTiles; i++)
            {
                var (cardGo, faceImg, fallbackTxt, _) = CreateTileCard($"V3OpponentBubbleTile_{i}", rootGo.transform, font, new Vector2(28f, 38f));
                cardGo.SetActive(false);
                _opponentBubbleTileCards[i] = cardGo;
                _opponentBubbleTileFaces[i] = faceImg;
                _opponentBubbleTileFallbacks[i] = fallbackTxt;
            }

            rootGo.SetActive(false);
        }

        private (GameObject cardGo, Image faceImg, TextMeshProUGUI? fallbackTxt, GameObject markBadge) CreateTileCard(
            string name,
            Transform parent,
            TMP_FontAsset? font,
            Vector2 cardSize)
        {
            var cardGo = new GameObject(name, typeof(RectTransform), typeof(Image));
            cardGo.transform.SetParent(parent, false);
            var cardRt = (RectTransform)cardGo.transform;
            cardRt.sizeDelta = cardSize;
            var cardBg = cardGo.GetComponent<Image>();
            cardBg.color = new Color(0.99f, 0.98f, 0.94f, 0.98f);
            cardBg.raycastTarget = false;

            var faceGo = new GameObject("Face", typeof(RectTransform), typeof(Image));
            faceGo.transform.SetParent(cardGo.transform, false);
            var faceRt = (RectTransform)faceGo.transform;
            faceRt.anchorMin = new Vector2(0.08f, 0.08f);
            faceRt.anchorMax = new Vector2(0.92f, 0.92f);
            faceRt.offsetMin = Vector2.zero;
            faceRt.offsetMax = Vector2.zero;
            var faceImg = faceGo.GetComponent<Image>();
            faceImg.preserveAspect = true;
            faceImg.raycastTarget = false;

            TextMeshProUGUI? fallbackTxt = null;
            if (font != null)
            {
                var txtGo = new GameObject("FallbackText");
                txtGo.SetActive(false);
                txtGo.transform.SetParent(cardGo.transform, false);
                Stretch(txtGo.AddComponent<RectTransform>());
                fallbackTxt = txtGo.AddComponent<TextMeshProUGUI>();
                fallbackTxt.font = font;
                fallbackTxt.fontSize = 11f;
                fallbackTxt.textWrappingMode = TextWrappingModes.NoWrap;
                fallbackTxt.fontStyle = FontStyles.Bold;
                fallbackTxt.color = new Color(0.12f, 0.16f, 0.22f, 1f);
                fallbackTxt.alignment = TextAlignmentOptions.Center;
                fallbackTxt.raycastTarget = false;
                txtGo.SetActive(false);
            }

            var markBadge = new GameObject("MarkStar", typeof(RectTransform), typeof(Image));
            markBadge.transform.SetParent(cardGo.transform, false);
            var mRt = (RectTransform)markBadge.transform;
            mRt.anchorMin = new Vector2(0.62f, 0.04f);
            mRt.anchorMax = new Vector2(0.96f, 0.28f);
            mRt.offsetMin = Vector2.zero;
            mRt.offsetMax = Vector2.zero;
            var mImg = markBadge.GetComponent<Image>();
            mImg.color = GoldBadgeColor;
            mImg.raycastTarget = false;
            markBadge.SetActive(false);

            return (cardGo, faceImg, fallbackTxt, markBadge);
        }

        private static void ShowRoundBadge(GameObject card, V3TableRenderState state, uint entityId)
        {
            var badge = card.transform.Find("MarkStar")?.GetComponent<Image>();
            if (badge == null) return;
            bool visible = state.MarkRounds.TryGetValue(entityId, out var left);
            badge.gameObject.SetActive(visible);
            if (!visible) return;
            badge.transform.SetAsLastSibling();
            badge.rectTransform.anchorMin = new Vector2(.01f,.02f);
            badge.rectTransform.anchorMax = new Vector2(.4f,.38f);
            var label = badge.GetComponentInChildren<Text>(true);
            if (label == null)
            {
                label = new GameObject("Rounds", typeof(RectTransform), typeof(Text)).GetComponent<Text>();
                label.transform.SetParent(badge.transform,false);
                label.rectTransform.anchorMin=Vector2.zero;
                label.rectTransform.anchorMax=Vector2.one;
                label.rectTransform.sizeDelta=Vector2.zero;
                label.font=Resources.GetBuiltinResource<Font>("LegacyRuntime.ttf");
                label.alignment=TextAnchor.MiddleCenter;
                label.color=Color.black;
                label.resizeTextForBestFit=true;
                label.resizeTextMinSize=5;
                label.resizeTextMaxSize=18;
                label.raycastTarget=false;
            }
            label.text=left.ToString();
        }

        private void SyncOpponentAnchors(V3TableRenderState state)
        {
            if (_opponentAnchorsRoot == null) return;

            bool anyVisible = state.HasBoardData && state.IsPrivateAuthorized;
            _opponentAnchorsRoot.gameObject.SetActive(anyVisible);

            for (int s = 1; s <= 3; s++)
            {
                Button? btn = _opponentAnchorButtons[s];
                if (btn == null) continue;
                bool active = anyVisible && state.Public[s].KnownHandTileIds.Count > 0;
                btn.gameObject.SetActive(active);
                btn.interactable = active;
            }
        }

        private void SyncOwnSleevePocket(V3TableRenderState? state)
        {
            if (_ownSleevePocketRoot == null) return;

            bool show = _graphic != null &&
                        _graphic.RenderOwnHand &&
                        state != null &&
                        state.HasBoardData &&
                        state.IsPrivateAuthorized &&
                        state.SleeveTiles.Count > 0;

            _ownSleevePocketRoot.gameObject.SetActive(show);
            if (!show || state == null)
            {
                _visibleSleeveTileCount = 0;
                for (int i = 0; i < _ownSleeveCardRoots.Length; i++)
                {
                    if (_ownSleeveCardRoots[i] != null) _ownSleeveCardRoots[i]!.SetActive(false);
                }
                return;
            }

            int count = Mathf.Min(state.SleeveTiles.Count, MaxOwnSleeveTiles);
            _visibleSleeveTileCount = count;
            float panelWidth = Mathf.Max(104f, 16f + count * 30f);
            _ownSleevePocketRoot.sizeDelta = new Vector2(panelWidth, 74f);
            if (_ownSleeveHeaderText != null)
            {
                _ownSleeveHeaderText.text = $"袖牌 {count}张 | 不可打出";
            }

            for (int i = 0; i < _ownSleeveCardRoots.Length; i++)
            {
                GameObject? card = _ownSleeveCardRoots[i];
                if (card == null) continue;
                if (i < count)
                {
                    int face = state.SleeveTiles[i];
                    bool marked = i < state.SleeveTileMarked.Count && state.SleeveTileMarked[i];
                    card.SetActive(true);
                    ApplyCardVisual(_ownSleeveFaceImages[i], _ownSleeveFallbackTexts[i], face);
                    if (_ownSleeveMarkBadges[i] != null)
                    {
                        GameObject badge = _ownSleeveMarkBadges[i]!;
                        badge.SetActive(marked);
                        var group = badge.GetComponent<CanvasGroup>();
                        if (group == null) group = badge.AddComponent<CanvasGroup>();
                        group.alpha = i < state.SleeveTileIds.Count ? MarkExpiryAlpha(state.SleeveTileIds[i]) : 1f;
                        group.blocksRaycasts = false;
                    }
                }
                else
                {
                    card.SetActive(false);
                }
            }
        }

        private void SyncOpponentBubble(V3TableRenderState state)
        {
            if (_opponentBubbleRoot == null) return;

            if (_openBubbleSeat < 1 ||
                _openBubbleSeat > 3 ||
                !state.HasBoardData ||
                !state.IsPrivateAuthorized ||
                state.Public[_openBubbleSeat].KnownHandTileIds.Count == 0)
            {
                CloseOpponentBubble();
                return;
            }

            V3PublicSeat seat = state.Public[_openBubbleSeat];
            var visibleIndices = new List<int>();
            for (int i = 0; i < seat.KnownHandTileIds.Count && visibleIndices.Count < MaxOpponentBubbleTiles; i++)
                if (MarkExpiryAlpha(seat.KnownHandTileIds[i]) > 0f) visibleIndices.Add(i);
            int count = visibleIndices.Count;
            if (count == 0) { CloseOpponentBubble(); return; }
            _visibleBubbleTileCount = count;

            if (_opponentBubbleBackdropGo != null) _opponentBubbleBackdropGo.SetActive(true);
            _opponentBubbleRoot.gameObject.SetActive(true);

            int wind = seat.Wind >= 0 && seat.Wind < V3TableRenderState.Winds.Length ? seat.Wind : -1;
            string seatName = _openBubbleSeat switch
            {
                1 => "上家",
                2 => "对家",
                3 => "下家",
                _ => "对手"
            };
            string windPrefix = wind >= 0 ? $"[{V3TableRenderState.Winds[wind]}] " : string.Empty;
            if (_opponentBubbleTitle != null)
            {
                _opponentBubbleTitle.text = $"{windPrefix}{seatName} 落汗 ({count}张)";
            }

            const float cardW = 28f;
            const float cardH = 38f;
            const float gapX = 4f;
            const float gapY = 4f;
            int cols = Mathf.Clamp(count, 1, 6);
            int rows = Mathf.Max(1, (count + 5) / 6);
            float bubbleW = Mathf.Max(196f, 20f + cols * cardW + Mathf.Max(0, cols - 1) * gapX);
            float bubbleH = 38f + rows * cardH + Mathf.Max(0, rows - 1) * gapY;
            _opponentBubbleRoot.sizeDelta = new Vector2(bubbleW, bubbleH);

            for (int i = 0; i < _opponentBubbleTileCards.Length; i++)
            {
                GameObject? card = _opponentBubbleTileCards[i];
                if (card == null) continue;
                if (i < count)
                {
                    int col = i % 6;
                    int row = i / 6;
                    var rt = (RectTransform)card.transform;
                    rt.anchorMin = rt.anchorMax = new Vector2(0f, 1f);
                    rt.pivot = new Vector2(0f, 1f);
                    rt.anchoredPosition = new Vector2(10f + col * (cardW + gapX), -28f - row * (cardH + gapY));

                    int sourceIndex = visibleIndices[i];
                    int face = sourceIndex < seat.KnownHandFaces.Count
                        ? seat.KnownHandFaces[sourceIndex]
                        : (V3FaceCatalog.TryMapTileIdToFaceIndex(seat.KnownHandTileIds[sourceIndex], out int f) ? f : -1);
                    uint entityId = seat.KnownHandTileIds[sourceIndex];
                    card.name = $"V3OpponentBubbleTile_{i}_id{entityId}";
                    card.SetActive(true);
                    var group = card.GetComponent<CanvasGroup>();
                    if (group == null) group = card.AddComponent<CanvasGroup>();
                    group.alpha = MarkExpiryAlpha(entityId); group.blocksRaycasts = false;
                    ShowRoundBadge(card, state, entityId);
                    ApplyCardVisual(_opponentBubbleTileFaces[i], _opponentBubbleTileFallbacks[i], face);
                }
                else
                {
                    card.SetActive(false);
                }
            }

            PositionOpponentBubble(_openBubbleSeat, bubbleW, bubbleH);
        }

        private float MarkExpiryAlpha(uint id) => _markExpiryFade && _markPulseIds.Contains(id) && _graphic != null
            ? _graphic.MarkPulseBadgeOpacity : 1f;

        private void PositionOpponentBubble(int screenSeat, float bubbleW, float bubbleH)
        {
            if (_opponentBubbleRoot == null) return;
            var parentRt = transform as RectTransform;
            Rect parentRect = parentRt != null ? parentRt.rect : default;
            float w = parentRect.width > 1f ? parentRect.width : DesignViewport.DesignWidth;
            float h = parentRect.height > 1f ? parentRect.height : DesignViewport.DesignHeight;

            float scaleX = w / DesignViewport.DesignWidth;
            float scaleY = h / DesignViewport.DesignHeight;

            // Default anchor positions relative to DesignViewport coordinates (top-left origin 1280x720).
            // Positioned on open felt beside each opponent's hand while staying strictly clear of upper
            // banners (-285, +198..+254 / +225, +212..+240) and lower own hand / cheat controls.
            float targetDesignX;
            float targetDesignY;
            if (screenSeat == 1)
            {
                targetDesignX = 280f + (bubbleW * 0.5f) / Mathf.Max(0.25f, scaleX);
                targetDesignY = 390f;
            }
            else if (screenSeat == 3)
            {
                targetDesignX = 1000f - (bubbleW * 0.5f) / Mathf.Max(0.25f, scaleX);
                targetDesignY = 390f;
            }
            else
            {
                targetDesignX = 640f;
                targetDesignY = 88f + (bubbleH * 0.5f) / Mathf.Max(0.25f, scaleY);
            }

            float posX = (targetDesignX / DesignViewport.DesignWidth - 0.5f) * w;
            float posY = (0.5f - targetDesignY / DesignViewport.DesignHeight) * h;

            float halfW = bubbleW * 0.5f;
            float halfH = bubbleH * 0.5f;
            float minX = -w * 0.5f + halfW + 8f;
            float maxX = w * 0.5f - halfW - 8f;
            // Reserve the bottom lane for own hand and bottom action/cheat buttons.
            float bottomReserve = Mathf.Min(h * 0.35f, 136f * scaleY);
            float minY = -h * 0.5f + bottomReserve + halfH;
            float maxY = h * 0.5f - halfH - 8f;
            if (minY > maxY) minY = maxY = 0f;

            _opponentBubbleRoot.anchorMin = _opponentBubbleRoot.anchorMax = new Vector2(0.5f, 0.5f);
            _opponentBubbleRoot.pivot = new Vector2(0.5f, 0.5f);
            _opponentBubbleRoot.anchoredPosition = new Vector2(
                Mathf.Clamp(posX, minX, maxX),
                Mathf.Clamp(posY, minY, maxY));
        }

        private void ApplyCardVisual(Image? faceImg, TextMeshProUGUI? fallbackTxt, int faceIndex)
        {
            Sprite? sprite = _faceSprites != null && faceIndex >= 0 && faceIndex < _faceSprites.Length
                ? _faceSprites[faceIndex]
                : null;
            if (faceImg != null)
            {
                faceImg.sprite = sprite;
                faceImg.enabled = sprite != null;
                faceImg.color = Color.white;
            }
            if (fallbackTxt != null)
            {
                bool showText = sprite == null && faceIndex >= 0;
                fallbackTxt.gameObject.SetActive(showText);
                if (showText)
                {
                    fallbackTxt.text = FormatFaceShortLabel(faceIndex);
                }
            }
        }

        private static string FormatFaceShortLabel(int faceIndex)
        {
            if (faceIndex == 34) return "红5m";
            if (faceIndex == 35) return "红5p";
            if (faceIndex == 36) return "红5s";
            if (faceIndex >= 0 && faceIndex < 9) return $"{faceIndex + 1}m";
            if (faceIndex >= 9 && faceIndex < 18) return $"{faceIndex - 8}p";
            if (faceIndex >= 18 && faceIndex < 27) return $"{faceIndex - 17}s";
            if (faceIndex == 27) return "东";
            if (faceIndex == 28) return "南";
            if (faceIndex == 29) return "西";
            if (faceIndex == 30) return "北";
            if (faceIndex == 31) return "白";
            if (faceIndex == 32) return "发";
            if (faceIndex == 33) return "中";
            return "?";
        }

        private static V3Appearance CloneAppearance(V3Appearance source)
        {
            return new V3Appearance
            {
                face = source.face,
                edge = source.edge,
                back = source.back,
                meldDepth = source.meldDepth,
                riverDepth = source.riverDepth,
                offsets = (Vector2[])source.offsets.Clone(),
                scales = (float[])source.scales.Clone(),
                facePalette = source.facePalette,
                edgePalette = source.edgePalette,
                backPalette = source.backPalette
            };
        }

        private static void Stretch(RectTransform rt)
        {
            rt.anchorMin = Vector2.zero;
            rt.anchorMax = Vector2.one;
            rt.offsetMin = Vector2.zero;
            rt.offsetMax = Vector2.zero;
        }

        private sealed class V3OwnTileSlotHitTarget : MonoBehaviour, ICanvasRaycastFilter, IPointerDownHandler, IBeginDragHandler, IDragHandler, IEndDragHandler
        {
            private V3TableGraphic? _graphic;
            private int _slotIndex;
            private V3TableView? _owner;

            public void Configure(V3TableGraphic graphic, int slotIndex, V3TableView owner)
            {
                _graphic = graphic;
                _slotIndex = slotIndex;
                _owner = owner;
            }

            public bool IsRaycastLocationValid(Vector2 sp, Camera eventCamera)
            {
                return _graphic != null && _graphic.IsPointInsideOwnTileScreenPoint(_slotIndex, sp, eventCamera);
            }

            public void OnPointerDown(PointerEventData eventData)
            {
                if (eventData.button == PointerEventData.InputButton.Left && _owner != null)
                    _owner.PressOwnSlot(_slotIndex, eventData);
            }

            public void OnBeginDrag(PointerEventData data) => _owner?.BeginWallDrag(_slotIndex, data);
            public void OnDrag(PointerEventData data) => _owner?.MoveWallDrag(_slotIndex, data);
            public void OnEndDrag(PointerEventData data) => _owner?.EndWallDrag(_slotIndex, data);
        }

        private sealed class V3OpponentAnchorHitTarget : MonoBehaviour, ICanvasRaycastFilter
        {
            private V3TableGraphic? _graphic;
            private int _screenSeat;

            public void Configure(V3TableGraphic graphic, int screenSeat)
            {
                _graphic = graphic;
                _screenSeat = screenSeat;
            }

            public bool IsRaycastLocationValid(Vector2 sp, Camera eventCamera)
            {
                return _graphic != null && _graphic.IsPointInsideOpponentAnchorScreenPoint(_screenSeat, sp, eventCamera);
            }
        }
    }
}
