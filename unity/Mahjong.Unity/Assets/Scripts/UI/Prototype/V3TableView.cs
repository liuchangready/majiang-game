#nullable enable
using System;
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
    public sealed class V3TableView : MonoBehaviour
    {
        private static readonly Color32 CyanLabelColor = new Color32(108, 236, 244, 255);
        private static readonly Color32 FallbackFeltColor = new Color32(19, 64, 72, 255);
        public const int MaxOwnTileSlots = 14;

        private Image? _feltImage;
        private V3TableGraphic? _graphic;
        private readonly TextMeshProUGUI[] _windLabels = new TextMeshProUGUI[4];
        private TextMeshProUGUI? _roundLabel;
        private TextMeshProUGUI? _remainingLabel;
        private TextMeshProUGUI? _riichiSticksLabel;
        private TextMeshProUGUI? _honbaLabel;
        private RectTransform? _ownHandSlotsRoot;
        private readonly Button?[] _ownSlotButtons = new Button?[MaxOwnTileSlots];
        private readonly GameObject?[] _ownSlotMarkBadges = new GameObject?[MaxOwnTileSlots];
        private V3Appearance _defaultAppearance = new V3Appearance();
        private V3TableRenderState? _currentState;
        private bool _initialized;

        public event Action<int>? OwnTileSlotClicked;
        public event Action<int>? OwnTileSlotPointerDown;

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

            for (int s = 0; s < 4; s++)
            {
                _windLabels[s] = CreateCompassLabel($"V3CompassWind_{s}", font, 19f, Color.white, s);
            }

            _roundLabel = CreateCompassLabel("V3CompassRound", font, 20f, CyanLabelColor, 0);
            _remainingLabel = CreateCompassLabel("V3CompassRemaining", font, 16f, CyanLabelColor, 0);
            _riichiSticksLabel = CreateCompassLabel("V3CompassRiichiSticks", font, 14f, Color.white, 0);
            _honbaLabel = CreateCompassLabel("V3CompassHonba", font, 14f, Color.white, 0);

            CreateOwnHandSlots(font);

            _initialized = true;
            Clear();
        }

        public void ApplyState(V3TableRenderState state)
        {
            if (!_initialized || _graphic == null) return;
            if (state == null) throw new ArgumentNullException(nameof(state));

            // Keep configured theme appearance unless caller explicitly overrides palettes/presets.
            state.Skin.facePalette ??= _defaultAppearance.facePalette;
            state.Skin.edgePalette ??= _defaultAppearance.edgePalette;
            state.Skin.backPalette ??= _defaultAppearance.backPalette;

            _currentState = state;
            _graphic.Model = state;
            _graphic.SetVerticesDirty();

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
        }

        public void SetRenderOwnHand(bool enabled)
        {
            if (_graphic == null) return;
            if (_graphic.RenderOwnHand == enabled) return;
            _graphic.RenderOwnHand = enabled;
            _graphic.SetVerticesDirty();
            SyncOwnHandSlots(_currentState);
        }

        public void ClearOwnHand()
        {
            if (_currentState != null)
            {
                _currentState.Hand.Clear();
                _currentState.HandDisabled.Clear();
                _currentState.HandMarked.Clear();
                _currentState.Drawn = -1;
                _currentState.DrawnDisabled = false;
                _currentState.DrawnMarked = false;
                _currentState.Selected = -1;
                if (_graphic != null)
                {
                    _graphic.Model = _currentState;
                    _graphic.SetVerticesDirty();
                }
            }
            SyncOwnHandSlots(_currentState);
        }

        public void Clear()
        {
            var empty = new V3TableRenderState
            {
                HasBoardData = false,
                RoundName = "-",
                Skin = CloneAppearance(_defaultAppearance)
            };
            ApplyState(empty);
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
                    hitFilter.Configure(_graphic, slotIndex, idx => OwnTileSlotPointerDown?.Invoke(idx));
                }

                var btn = slotGo.GetComponent<Button>();
                btn.transition = Selectable.Transition.None;
                btn.navigation = new Navigation { mode = Navigation.Mode.None };
                btn.onClick.AddListener(() => OwnTileSlotClicked?.Invoke(slotIndex));

                var badgeGo = new GameObject("V3OwnTileMarkBadge", typeof(RectTransform), typeof(Image));
                badgeGo.transform.SetParent(slotGo.transform, false);
                var badgeRect = (RectTransform)badgeGo.transform;
                badgeRect.anchorMin = new Vector2(0.62f, 0.04f);
                badgeRect.anchorMax = new Vector2(0.94f, 0.24f);
                badgeRect.offsetMin = Vector2.zero;
                badgeRect.offsetMax = Vector2.zero;
                var badgeImg = badgeGo.GetComponent<Image>();
                badgeImg.color = new Color(0.98f, 0.78f, 0.16f, 0.96f);
                badgeImg.raycastTarget = false;

                if (font != null)
                {
                    var starGo = new GameObject("Star");
                    starGo.SetActive(false);
                    starGo.transform.SetParent(badgeGo.transform, false);
                    Stretch(starGo.AddComponent<RectTransform>());
                    var starTxt = starGo.AddComponent<TextMeshProUGUI>();
                    starTxt.font = font;
                    starTxt.text = "★";
                    starTxt.fontSize = 11f;
                    starTxt.fontStyle = FontStyles.Bold;
                    starTxt.alignment = TextAlignmentOptions.Center;
                    starTxt.color = new Color(0.12f, 0.08f, 0.02f, 1f);
                    starTxt.raycastTarget = false;
                    starGo.SetActive(true);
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
                    if (_ownSlotButtons[i] != null) _ownSlotButtons[i]!.gameObject.SetActive(false);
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
                    btn.interactable = !disabled;
                    if (badge != null)
                    {
                        bool marked = i < handCount
                            ? (i < state.HandMarked.Count && state.HandMarked[i])
                            : state.DrawnMarked;
                        badge.SetActive(marked);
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

        private sealed class V3OwnTileSlotHitTarget : MonoBehaviour, ICanvasRaycastFilter, IPointerDownHandler
        {
            private V3TableGraphic? _graphic;
            private int _slotIndex;
            private Action<int>? _onPointerDown;

            public void Configure(V3TableGraphic graphic, int slotIndex, Action<int> onPointerDown)
            {
                _graphic = graphic;
                _slotIndex = slotIndex;
                _onPointerDown = onPointerDown;
            }

            public bool IsRaycastLocationValid(Vector2 sp, Camera eventCamera)
            {
                return _graphic != null && _graphic.IsPointInsideOwnTileScreenPoint(_slotIndex, sp, eventCamera);
            }

            public void OnPointerDown(PointerEventData eventData)
            {
                _onPointerDown?.Invoke(_slotIndex);
            }
        }
    }
}
