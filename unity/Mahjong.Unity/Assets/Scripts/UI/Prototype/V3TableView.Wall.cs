#nullable enable
using System;
using TMPro;
using UnityEngine;
using UnityEngine.UI;
using UnityEngine.EventSystems;

namespace Mahjong.Unity.UI.Prototype
{
    public sealed partial class V3TableView
    {
        private const int WallCellsPerPage = 48;
        private GameObject? _wallPanel;
        private Button? _wallToggle;
        private Button? _wallIndicatorToggle;
        private Button? _wallPrevious;
        private Button? _wallNext;
        private TextMeshProUGUI? _wallPageText;
        private TextMeshProUGUI? _wallOfferText;
        private TextMeshProUGUI? _wallHintText;
        private Button? _wallConfirm;
        private Button? _wallKeep;
        private V3WallGridGraphic? _wallGrid;
        private readonly Image?[] _wallCellImages = new Image?[WallCellsPerPage];
        private readonly Image?[] _wallCellFaces = new Image?[WallCellsPerPage];
        private readonly Button?[] _wallCellButtons = new Button?[WallCellsPerPage];
        private readonly Button?[] _wallSpecialButtons = new Button?[18];
        private readonly Image?[] _wallSpecialFaces = new Image?[18];
        private int _wallPage;
        private string _wallPressedKey = string.Empty;
        private string _wallActionKey = string.Empty;
        private string _wallActionPressed = string.Empty;
        private long _wallActionRevision;
        private long _wallPressedRevision;
        private bool _wallOfferActive;
        private bool _wallCanConfirm;
        private bool _wallCanKeep;
        private CanvasGroup? _wallPassiveGroup;
        private float _wallCloseStart = -1f;
        private int _motionSiblingBeforeWall = -1;

        public bool IsWallOpen => _wallPanel != null && _wallPanel.activeSelf;

        public bool TryCaptureWallSlot(int kind, int index, string candidateId, out V3MotionPose pose)
        {
            pose = default;
            if (!IsWallOpen || _currentState == null || !_currentState.IsPrivateAuthorized || _graphic == null || string.IsNullOrEmpty(candidateId)) return false;
            V3WallSlot? match = null;
            foreach (V3WallSlot slot in _currentState.WallSlots)
                if (slot.Kind == kind && slot.Index == index && slot.Selectable && slot.Occupied &&
                    string.Equals(slot.CandidateId, candidateId, StringComparison.Ordinal))
                { if (match != null) return false; match = slot; }
            if (match == null || (kind == 1 && match.Page != _wallPage)) return false;
            int buttonIndex = kind == 1 ? match.Column * 4 + match.Row : kind == 2 ? index : kind == 3 ? 14 + index : -1;
            Button? button = kind == 1 ? (buttonIndex >= 0 && buttonIndex < _wallCellButtons.Length ? _wallCellButtons[buttonIndex] : null) :
                (buttonIndex >= 0 && buttonIndex < _wallSpecialButtons.Length ? _wallSpecialButtons[buttonIndex] : null);
            if (button == null || !button.gameObject.activeInHierarchy) return false;
            Rect rect = _graphic.rectTransform.rect;
            if (rect.width <= .001f || rect.height <= .001f) return false;
            var corners = new Vector3[4];
            ((RectTransform)button.transform).GetWorldCorners(corners);
            V3MotionPoint Point(int i)
            {
                Vector3 p = _graphic.rectTransform.InverseTransformPoint(corners[i]);
                return new V3MotionPoint((p.x - rect.xMin) * 1080f / rect.width, (rect.yMax - p.y) * 600f / rect.height);
            }
            pose = new V3MotionPose(Point(1), Point(2), Point(3), Point(0));
            return true;
        }
        public bool HasWallFontCharacters(string text) => _wallPageText != null && _wallPageText.font != null &&
            _wallPageText.font.TryAddCharacters(text, out _);
        public event Action<int, int, string>? WallSlotClicked;
        public event Action? WallToggleRequested;
        public event Action? WallConfirmRequested;
        public event Action? WallKeepRequested;
        public event Action<bool>? WallVisibilityChanged;

        private void InitializeWall(TMP_FontAsset? font)
        {
            _wallToggle = MakeWallButton(transform, "V3WallToggle", "牌山", font);
            PlaceWallRect((RectTransform)_wallToggle.transform, new Vector2(.76f, .92f), new Vector2(.90f, .99f));
            _wallToggle.onClick.AddListener(() => WallToggleRequested?.Invoke());
            _wallIndicatorToggle = MakeWallButton(transform, "V3WallIndicatorToggle", "", font);
            Rect rack = V3TableGraphic.DoraRackTableRect;
            PlaceWallRect((RectTransform)_wallIndicatorToggle.transform,
                new Vector2(rack.xMin / 1080f, 1f - rack.yMax / 600f),
                new Vector2(rack.xMax / 1080f, 1f - rack.yMin / 600f));
            _wallIndicatorToggle.GetComponent<Image>().color = Color.clear;
            _wallIndicatorToggle.onClick.AddListener(() => WallToggleRequested?.Invoke());

            var panel = new GameObject("V3WallPanel", typeof(RectTransform), typeof(Image));
            panel.transform.SetParent(transform, false);
            PlaceWallRect((RectTransform)panel.transform, new Vector2(.08f, .43f), new Vector2(.92f, .82f));
            panel.GetComponent<Image>().color = new Color(.025f, .08f, .16f, .97f);
            _wallPanel = panel;
            _wallPassiveGroup = panel.AddComponent<CanvasGroup>();
            var grid = new GameObject("V3WallGridMesh", typeof(RectTransform), typeof(CanvasRenderer), typeof(V3WallGridGraphic));
            grid.transform.SetParent(panel.transform, false);
            Stretch((RectTransform)grid.transform);
            _wallGrid = grid.GetComponent<V3WallGridGraphic>();
            _wallGrid.FaceAtlas = _graphic != null ? _graphic.mainTexture : null;
            _wallGrid.raycastTarget = false;
            for (int i = 0; i < WallCellsPerPage; i++)
            {
                int cell = i;
                Button button = MakeWallButton(panel.transform, "WallCell_" + i, "", font);
                int column = i / 4;
                int row = i % 4;
                Rect bounds = V3WallGridGraphic.LiveCell(column, row);
                PlaceWallRect((RectTransform)button.transform, bounds.min, bounds.max);
                _wallCellButtons[i] = button;
                _wallCellImages[i] = button.GetComponent<Image>();
                var face = new GameObject("Face", typeof(RectTransform), typeof(Image));
                face.transform.SetParent(button.transform, false);
                Stretch((RectTransform)face.transform);
                _wallCellFaces[i] = face.GetComponent<Image>();
                _wallCellFaces[i]!.raycastTarget = false;
                button.onClick.AddListener(() => OnWallCellClicked(cell));
                button.gameObject.AddComponent<V3WallPointer>().Pressed = () => CaptureWallPointer(FindWallCell(_currentState, _wallPage, cell));
            }
            for (int i = 0; i < _wallSpecialButtons.Length; i++)
            {
                int cell = i;
                Button button = MakeWallButton(panel.transform, "WallSpecial_" + i, "", font);
                Rect bounds = V3WallGridGraphic.SpecialCell(i);
                PlaceWallRect((RectTransform)button.transform, bounds.min, bounds.max);
                var face = new GameObject("Face", typeof(RectTransform), typeof(Image));
                face.transform.SetParent(button.transform, false);
                Stretch((RectTransform)face.transform);
                _wallSpecialButtons[i] = button;
                _wallSpecialFaces[i] = face.GetComponent<Image>();
                _wallSpecialFaces[i]!.raycastTarget = false;
                button.onClick.AddListener(() => OnWallSpecialClicked(cell));
                button.gameObject.AddComponent<V3WallPointer>().Pressed = () => CaptureWallPointer(FindSpecial(_currentState, cell < 14 ? 2 : 3, cell < 14 ? cell : cell - 14));
            }
            _wallPrevious = MakeWallButton(panel.transform, "WallPrevious", "上页", font);
            PlaceWallRect((RectTransform)_wallPrevious.transform, new Vector2(.27f, .02f), new Vector2(.40f, .14f));
            _wallPrevious.onClick.AddListener(() => { _wallPage--; SyncWall(_currentState); });
            _wallNext = MakeWallButton(panel.transform, "WallNext", "下页", font);
            PlaceWallRect((RectTransform)_wallNext.transform, new Vector2(.60f, .02f), new Vector2(.73f, .14f));
            _wallNext.onClick.AddListener(() => { _wallPage++; SyncWall(_currentState); });
            Button pageLabel = MakeWallButton(panel.transform, "WallPage", "", font);
            pageLabel.interactable = false;
            PlaceWallRect((RectTransform)pageLabel.transform, new Vector2(.41f, .02f), new Vector2(.59f, .14f));
            _wallPageText = pageLabel.GetComponentInChildren<TextMeshProUGUI>();
            Button offerLabel = MakeWallButton(panel.transform, "WallOfferStatus", "", font);
            offerLabel.interactable = false;
            offerLabel.GetComponent<Image>().raycastTarget = false;
            PlaceWallRect((RectTransform)offerLabel.transform, new Vector2(.02f, .88f), new Vector2(.98f, .99f));
            _wallOfferText = offerLabel.GetComponentInChildren<TextMeshProUGUI>();
            Button hintLabel = MakeWallButton(panel.transform, "WallDrawHint", "", font);
            hintLabel.interactable = false;
            hintLabel.GetComponent<Image>().raycastTarget = false;
            PlaceWallRect((RectTransform)hintLabel.transform, new Vector2(.02f, .88f), new Vector2(.98f, .99f));
            _wallHintText = hintLabel.GetComponentInChildren<TextMeshProUGUI>();
            _wallConfirm = MakeWallButton(panel.transform, "WallConfirm", "确认换牌", font);
            PlaceWallRect((RectTransform)_wallConfirm.transform, new Vector2(.75f, .02f), new Vector2(.87f, .14f));
            _wallConfirm.onClick.AddListener(() => { if (ConsumeWallAction(true)) WallConfirmRequested?.Invoke(); });
            _wallConfirm.gameObject.AddComponent<V3WallPointer>().Pressed = () => CaptureWallAction(true);
            _wallKeep = MakeWallButton(panel.transform, "WallKeep", "保持原状", font);
            PlaceWallRect((RectTransform)_wallKeep.transform, new Vector2(.87f, .02f), new Vector2(.99f, .14f));
            _wallKeep.onClick.AddListener(() => { if (ConsumeWallAction(false)) WallKeepRequested?.Invoke(); });
            _wallKeep.gameObject.AddComponent<V3WallPointer>().Pressed = () => CaptureWallAction(false);
            panel.SetActive(false);
        }

        private static Button MakeWallButton(Transform parent, string name, string label, TMP_FontAsset? font)
        {
            var go = new GameObject(name, typeof(RectTransform), typeof(Image), typeof(Button));
            go.transform.SetParent(parent, false);
            go.GetComponent<Image>().color = new Color(.10f, .27f, .34f, 1f);
            var textGo = new GameObject("Label", typeof(RectTransform), typeof(TextMeshProUGUI));
            textGo.transform.SetParent(go.transform, false);
            Stretch((RectTransform)textGo.transform);
            var text = textGo.GetComponent<TextMeshProUGUI>();
            if (font != null) text.font = font;
            text.text = label;
            text.alignment = TextAlignmentOptions.Center;
            text.enableAutoSizing = true;
            text.fontSizeMin = 8;
            text.fontSizeMax = 22;
            text.raycastTarget = false;
            return go.GetComponent<Button>();
        }

        private static void PlaceWallRect(RectTransform rect, Vector2 min, Vector2 max)
        {
            rect.anchorMin = min;
            rect.anchorMax = max;
            rect.offsetMin = rect.offsetMax = Vector2.zero;
        }

        public void ToggleWall()
        {
            if (_currentState == null || (!_currentState.HasLocalWallPositions && !_currentState.HasWallOffer) || _wallPanel == null) return;
            if (IsWallOpen) { CloseWall(); return; }
            if (HasActiveMotion) FastForwardMotion();
            CloseOpponentBubble();
            _wallPanel.SetActive(true);
            SyncWall(_currentState);
            WallVisibilityChanged?.Invoke(true);
        }

        public void CloseWall() => CloseWallCore(true);

        private void CloseWallCore(bool cancelMotion)
        {
            bool wasOpen = IsWallOpen;
            bool dismissing = _wallCloseStart >= 0f;
            _wallCloseStart = -1f;
            if (_wallPassiveGroup != null) { _wallPassiveGroup.alpha = 1f; _wallPassiveGroup.blocksRaycasts = true; _wallPassiveGroup.interactable = true; }
            if (_motionSiblingBeforeWall >= 0 && _motionGraphic != null)
            { _motionGraphic.transform.SetSiblingIndex(_motionSiblingBeforeWall); _motionSiblingBeforeWall = -1; }
            if (_wallGrid != null) { _wallGrid.HiddenKind = 0; _wallGrid.HiddenIndex = -1; _wallGrid.SetVerticesDirty(); }
            if (_wallPanel != null) _wallPanel.SetActive(false);
            _wallPressedKey = string.Empty;
            _wallActionPressed = string.Empty;
            _wallActionRevision++;
            if (wasOpen) WallVisibilityChanged?.Invoke(false);
            if (cancelMotion && dismissing && HasActiveMotion) FastForwardMotion();
        }

        public bool HoldWallForConfirmedExchange()
        {
            if (!IsWallOpen || _wallPassiveGroup == null) return false;
            _wallPassiveGroup.blocksRaycasts = false;
            _wallPassiveGroup.interactable = false;
            return true;
        }

        public void BeginWallDismiss(int kind, int index)
        {
            if (!IsWallOpen || _wallPassiveGroup == null) return;
            if (_wallGrid != null) { _wallGrid.HiddenKind = kind; _wallGrid.HiddenIndex = index; _wallGrid.SetVerticesDirty(); }
            _wallCloseStart = Time.realtimeSinceStartup;
            if (_motionGraphic != null)
            {
                _motionSiblingBeforeWall = _motionGraphic.transform.GetSiblingIndex();
                _motionGraphic.transform.SetAsLastSibling();
            }
        }

        private void TickWallDismiss()
        {
            if (_wallCloseStart < 0f || _wallPassiveGroup == null) return;
            float t = Mathf.Clamp01((Time.realtimeSinceStartup - _wallCloseStart) / .14f);
            _wallPassiveGroup.alpha = 1f - t;
            if (t >= 1f) CloseWallCore(false);
        }

        public bool OpenWallAt(int kind, int index)
        {
            if (_currentState == null || (!_currentState.HasLocalWallPositions && !_currentState.HasWallOffer) || _wallPanel == null) return false;
            bool located = false;
            foreach (V3WallSlot slot in _currentState.WallSlots)
                if (slot.Kind == kind && slot.Index == index && slot.Occupied && slot.Selectable)
                { _wallPage = slot.Page; located = true; break; }
            CloseOpponentBubble();
            _wallPanel.SetActive(true);
            SyncWall(_currentState);
            WallVisibilityChanged?.Invoke(true);
            return _currentState.HasLocalWallPositions && located;
        }

        public void SetWallOfferStatus(bool active, string text, bool canConfirm, bool canKeep)
        {
            if (_wallOfferActive != active || _wallCanConfirm != canConfirm || _wallCanKeep != canKeep) _wallActionRevision++;
            _wallOfferActive = active;
            _wallCanConfirm = canConfirm;
            _wallCanKeep = canKeep;
            if (_wallOfferText != null) { _wallOfferText.transform.parent.gameObject.SetActive(active); _wallOfferText.text = active ? text : string.Empty; }
            if (_wallHintText != null) _wallHintText.transform.parent.gameObject.SetActive(!active);
            if (_wallConfirm != null) { _wallConfirm.gameObject.SetActive(active); _wallConfirm.interactable = active && canConfirm; }
            if (_wallKeep != null) { _wallKeep.gameObject.SetActive(active); _wallKeep.interactable = active && canKeep; }
        }

        private void SyncWall(V3TableRenderState? state)
        {
            bool available = state != null && (state.HasLocalWallPositions || state.HasWallOffer);
            string actionKey = state == null ? string.Empty : state.WallAuthorityKey + "|" + state.WallSnapshotKey + "|" + state.WallOfferId + "|" + state.WallSelectionKey;
            if (!string.Equals(_wallActionKey, actionKey, StringComparison.Ordinal)) { _wallActionKey = actionKey; _wallActionRevision++; }
            if (_wallHintText != null) _wallHintText.text = state?.WallDrawHint ?? string.Empty;
            if (_wallToggle != null) _wallToggle.gameObject.SetActive(available);
            if (_wallIndicatorToggle != null) _wallIndicatorToggle.gameObject.SetActive(available);
            if (!available)
            {
                CloseWall();
                if (_wallGrid != null) { _wallGrid.State = null; _wallGrid.SetVerticesDirty(); }
                foreach (Image? face in _wallCellFaces) if (face != null) { face.sprite = null; face.enabled = false; }
                foreach (Image? face in _wallSpecialFaces) if (face != null) { face.sprite = null; face.enabled = false; }
                return;
            }
            int pageCount = Math.Max(1, (state!.WallSpan + WallCellsPerPage - 1) / WallCellsPerPage);
            _wallPage = Math.Max(0, Math.Min(_wallPage, pageCount - 1));
            if (_wallPageText != null) _wallPageText.text = $"{_wallPage + 1} / {pageCount}";
            if (_wallGrid != null) { _wallGrid.State = state; _wallGrid.Page = _wallPage; _wallGrid.SetVerticesDirty(); }
            if (_wallPrevious != null) _wallPrevious.interactable = _wallPage > 0;
            if (_wallNext != null) _wallNext.interactable = _wallPage + 1 < pageCount;
            for (int i = 0; i < WallCellsPerPage; i++)
            {
                V3WallSlot? slot = FindWallCell(state, _wallPage, i);
                if (_wallCellButtons[i] == null) continue;
                _wallCellButtons[i]!.gameObject.SetActive(slot != null && slot.Occupied);
                _wallCellButtons[i]!.interactable = slot != null && slot.Selectable;
                var label = _wallCellButtons[i]!.GetComponentInChildren<TextMeshProUGUI>();
                if (label != null) { label.text = ""; label.transform.SetAsLastSibling(); }
                if (_wallCellImages[i] != null && slot != null)
                    _wallCellImages[i]!.color = Color.clear;
                if (_wallCellFaces[i] != null)
                {
                    int face = slot?.Face ?? -1;
                    _wallCellFaces[i]!.sprite = null;
                    _wallCellFaces[i]!.enabled = false;
                }
            }
            for (int i = 0; i < _wallSpecialButtons.Length; i++)
            {
                int kind = i < 14 ? 2 : 3;
                int index = i < 14 ? i : i - 14;
                V3WallSlot? slot = FindSpecial(state, kind, index);
                Button? button = _wallSpecialButtons[i];
                if (button == null) continue;
                button.gameObject.SetActive(slot != null);
                button.interactable = slot != null && slot.Selectable;
                var label = button.GetComponentInChildren<TextMeshProUGUI>();
                if (label != null) { label.text = slot != null && !slot.Selected && slot.Face < 0 ? (kind == 3 ? "补" : index < 4 ? "岭" : index % 2 == 0 ? "宝" : "里") : ""; label.color = Color.white; label.alignment = TextAlignmentOptions.Center; label.transform.SetAsLastSibling(); }
                Image bg = button.GetComponent<Image>();
                bg.color = Color.clear;
                Image? face = _wallSpecialFaces[i];
                if (face != null)
                {
                    int faceIndex = slot?.Face ?? -1;
                    face.sprite = null;
                    face.enabled = false;
                }
            }
        }

        private static V3WallSlot? FindWallCell(V3TableRenderState? state, int page, int cell)
        {
            if (state == null) return null;
            foreach (V3WallSlot slot in state.WallSlots)
                if (slot.Kind == 1 && slot.Page == page && slot.Column * 4 + slot.Row == cell) return slot;
            return null;
        }

        private void OnWallCellClicked(int cell)
        {
            if (_currentState == null || !IsWallOpen) return;
            V3WallSlot? slot = FindWallCell(_currentState, _wallPage, cell);
            if (slot != null && slot.Selectable && ConsumeWallPointer(slot)) WallSlotClicked?.Invoke(slot.Kind, slot.Index, slot.CandidateId);
        }

        private static V3WallSlot? FindSpecial(V3TableRenderState? state, int kind, int index)
        {
            if (state == null) return null;
            foreach (V3WallSlot slot in state.WallSlots)
                if (slot.Kind == kind && slot.Index == index) return slot;
            return null;
        }

        private void OnWallSpecialClicked(int cell)
        {
            if (_currentState == null || !IsWallOpen) return;
            V3WallSlot? slot = FindSpecial(_currentState, cell < 14 ? 2 : 3, cell < 14 ? cell : cell - 14);
            if (slot != null && slot.Selectable && ConsumeWallPointer(slot)) WallSlotClicked?.Invoke(slot.Kind, slot.Index, slot.CandidateId);
        }

        private string WallPointerKey(V3WallSlot? slot) => slot == null || !slot.Selectable || _currentState == null
            ? string.Empty
            : _currentState.WallAuthorityKey + "|" + _currentState.WallSnapshotKey + "|" + _currentState.WallOfferId + "|" + slot.Kind + "|" + slot.Index + "|" + slot.CandidateId + "|" +
              (slot.CandidateTileId.HasValue ? slot.CandidateTileId.Value.ToString() : "?");

        private void CaptureWallPointer(V3WallSlot? slot) => _wallPressedKey = WallPointerKey(slot);

        private bool ConsumeWallPointer(V3WallSlot slot)
        {
            string key = WallPointerKey(slot);
            bool valid = key.Length > 0 && string.Equals(_wallPressedKey, key, StringComparison.Ordinal);
            _wallPressedKey = string.Empty;
            return valid;
        }

        private void CaptureWallAction(bool confirm)
        {
            _wallActionPressed = IsWallOpen && _wallOfferActive && (confirm ? _wallCanConfirm : _wallCanKeep)
                ? (confirm ? "confirm" : "keep") : string.Empty;
            _wallPressedRevision = _wallActionRevision;
        }

        private bool ConsumeWallAction(bool confirm)
        {
            string expected = confirm ? "confirm" : "keep";
            bool valid = IsWallOpen && _wallOfferActive && (confirm ? _wallCanConfirm : _wallCanKeep) &&
                _wallPressedRevision == _wallActionRevision && string.Equals(_wallActionPressed, expected, StringComparison.Ordinal);
            _wallActionPressed = string.Empty;
            return valid;
        }

        private sealed class V3WallPointer : MonoBehaviour, IPointerDownHandler
        {
            public Action? Pressed;
            public void OnPointerDown(PointerEventData eventData) => Pressed?.Invoke();
        }
    }
}
