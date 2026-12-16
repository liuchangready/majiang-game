#nullable enable
using System;
using TMPro;
using UnityEngine;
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

        private Image? _feltImage;
        private V3TableGraphic? _graphic;
        private readonly TextMeshProUGUI[] _windLabels = new TextMeshProUGUI[4];
        private TextMeshProUGUI? _roundLabel;
        private TextMeshProUGUI? _remainingLabel;
        private TextMeshProUGUI? _riichiSticksLabel;
        private TextMeshProUGUI? _honbaLabel;
        private V3Appearance _defaultAppearance = new V3Appearance();
        private V3TableRenderState? _currentState;
        private bool _initialized;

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

        public void Initialize(V3TableResources resources, TMP_FontAsset? font, bool renderOwnHand = false)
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
    }
}
