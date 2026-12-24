#nullable enable
using System.Collections.Generic;
using TMPro;
using UnityEngine;
using UnityEngine.UI;

namespace Mahjong.Unity.UI.Prototype
{
    // A single non-interactive frame. The real hand and action buttons own all input.
    internal sealed class V3TenpaiFrame : MaskableGraphic
    {
        public bool IsTile;
        protected override void OnPopulateMesh(VertexHelper mesh)
        {
            mesh.Clear();
            Rect r = rectTransform.rect;
            if (r.width < 10 || r.height < 10) return;
            void Fill(float inset, float cut, Color upper, Color lower)
            {
                float l = r.xMin + inset, b = r.yMin + inset, w = r.xMax - inset, t = r.yMax - inset;
                int start = mesh.currentVertCount;
                void Row(float y, float pad, Color tint)
                {
                    mesh.AddVert(new Vector2(l + pad, y), tint, Vector2.zero);
                    mesh.AddVert(new Vector2(w - pad, y), tint, Vector2.zero);
                }
                Row(t, cut, upper);
                Row(t - cut, 0, upper);
                Row(b + cut, 0, lower);
                Row(b, cut, lower);
                for (int i = start; i < start + 6; i += 2)
                {
                    mesh.AddTriangle(i, i + 1, i + 2);
                    mesh.AddTriangle(i + 1, i + 3, i + 2);
                }
            }
            if (IsTile)
            {
                Fill(0, 3, new Color32(255, 245, 221, 255), new Color32(162, 108, 53, 255));
                Fill(1, 2, new Color32(255, 254, 246, 255), new Color32(242, 229, 209, 255));
                return;
            }
            Fill(0, 10, new Color32(3, 9, 19, 130), new Color32(3, 9, 19, 200));
            Fill(2, 9, color, Color.Lerp(color, Color.black, .12f));
            Fill(4, 8, new Color32(12, 30, 51, 255), new Color32(4, 13, 30, 255));
        }
    }

    public sealed partial class V3TableView
    {
        private readonly V3Tenpai _tenpai = new V3Tenpai();
        private V3TenpaiFrame? _tenpaiFrame;
        private TextMeshProUGUI? _furitenCaption;
        private readonly List<(GameObject card, RawImage face, TextMeshProUGUI fallback, TextMeshProUGUI count)> _tenpaiTiles =
            new List<(GameObject, RawImage, TextMeshProUGUI, TextMeshProUGUI)>();

        private void InitializeTenpai()
        {
            var root = new GameObject("V3Tenpai", typeof(RectTransform), typeof(CanvasRenderer), typeof(V3TenpaiFrame));
            root.transform.SetParent(transform, false);
            _tenpaiFrame = root.GetComponent<V3TenpaiFrame>();
            _tenpaiFrame.raycastTarget = false;
            var rect = _tenpaiFrame.rectTransform;
            rect.anchorMin = rect.anchorMax = new Vector2(.5f, .24f);
            _furitenCaption = CreateTenpaiText("Furiten");
            _furitenCaption.color = new Color32(255, 68, 64, 255);
            _furitenCaption.text = "振听";
            root.SetActive(false);
        }

        private TextMeshProUGUI CreateTenpaiText(string name)
        {
            var label = CreateCompassLabel(name, _font, 20, Color.white, 0);
            label.transform.SetParent(_tenpaiFrame!.transform, false);
            label.rectTransform.anchorMin = label.rectTransform.anchorMax = new Vector2(.5f, .5f);
            return label;
        }

        private void ClearTenpai()
        {
            _tenpai.Clear();
            if (_tenpaiFrame != null) _tenpaiFrame.gameObject.SetActive(false);
            foreach (var tile in _tenpaiTiles)
            {
                tile.face.texture = null;
                tile.face.uvRect = default;
                tile.count.text = string.Empty;
                tile.fallback.text = string.Empty;
            }
        }

        private void PrepareTenpai(V3TableRenderState state)
        {
            if (!state.ShowTenpai || !state.IsPrivateAuthorized)
            {
                ClearTenpai();
                return;
            }
            _tenpai.Evaluate(state);
            if (_tenpai.Waits.Count == 0 || state.Public[0].River.Count <= 12) return;

            // Fit long rivers above the strip. Use the shared appearance transform so the
            // discard flight, highlights and the final tile all agree on the same position.
            int rows = Mathf.Min(5, (state.Public[0].River.Count + 5) / 6);
            float bottom = V3TableGraphic.Project(0, 0, 55 + 26 * rows,
                2.6f * state.Skin.riverDepth / 100f, true).y;
            const float top = 328f, limit = 418f;
            float scale = (limit - top) / (bottom - top);
            if (state.Skin.scales[4] <= scale) return;
            state.Skin = CloneAppearance(state.Skin);
            state.Skin.scales[4] = scale;
            state.Skin.offsets[4].y = (top - 350f) * (1f - scale);
        }

        private void RefreshTenpaiVisibility()
        {
            if (_tenpaiFrame != null)
                _tenpaiFrame.gameObject.SetActive(!IsWallOpen && _graphic != null && _graphic.RenderOwnHand &&
                    _currentState?.IsPrivateAuthorized == true && _tenpai.Waits.Count > 0);
        }

        private void LayoutTenpai()
        {
            if (_tenpaiFrame == null || _furitenCaption == null) return;
            int count = _tenpai.Waits.Count;
            if (count == 0) { RefreshTenpaiVisibility(); return; }

            bool red = _tenpai.Furiten;
            bool preview = _currentState?.TenpaiPreview == true;
            bool compact = count > 3;
            int columns = compact ? (count + 1) / 2 : count;
            float step = compact ? Mathf.Min(68f, 304f / columns) : 94f;
            float row = compact ? (red ? 29f : 34f) : (red ? 48f : 54f);
            float extra = red ? (compact ? 16f : 21f) : 0;
            float h = row * (compact ? 2 : 1) + extra + (compact ? 14 : 20);
            var root = _tenpaiFrame.rectTransform;
            root.sizeDelta = new Vector2(columns * step + 18, h);
            root.anchoredPosition = new Vector2(0, compact || red ? -5 : 0);
            _tenpaiFrame.color = red ? new Color32(255, 48, 47, 255) :
                preview ? new Color32(118, 239, 255, 255) : new Color32(255, 211, 125, 255);
            _furitenCaption.gameObject.SetActive(red);
            _furitenCaption.fontSize = compact ? 15 : 20;
            _furitenCaption.rectTransform.anchoredPosition = new Vector2(0, -h * .5f + extra * .5f + 6);

            while (_tenpaiTiles.Count < count)
            {
                var card = new GameObject("Wait" + _tenpaiTiles.Count, typeof(RectTransform), typeof(V3TenpaiFrame));
                card.transform.SetParent(root, false);
                var bg = card.GetComponent<V3TenpaiFrame>();
                bg.IsTile = true;
                bg.raycastTarget = false;
                var face = new GameObject("Face", typeof(RectTransform), typeof(RawImage)).GetComponent<RawImage>();
                face.transform.SetParent(card.transform, false);
                face.raycastTarget = false;
                Stretch(face.rectTransform);
                face.rectTransform.sizeDelta = new Vector2(-4, -5);
                var fallback = CreateTenpaiText("Fallback");
                fallback.transform.SetParent(card.transform, false);
                Stretch(fallback.rectTransform);
                fallback.color = new Color32(27, 39, 67, 255);
                fallback.fontSize = 11;
                _tenpaiTiles.Add((card, face, fallback, CreateTenpaiText("Unseen")));
            }
            for (int i = 0; i < _tenpaiTiles.Count; i++)
            {
                var slot = _tenpaiTiles[i];
                slot.card.SetActive(i < count);
                slot.count.gameObject.SetActive(i < count);
                if (i >= count) continue;
                var wait = _tenpai.Waits[i];
                int line = i / columns;
                int inRow = Mathf.Min(columns, count - line * columns);
                float x = (i % columns - (inRow - 1) * .5f) * step;
                float y = extra * .5f + (compact ? (.5f - line) * row : 0);
                float tileH = row - (compact ? 3 : 1);
                float tileW = tileH * .72f;
                var card = (RectTransform)slot.card.transform;
                card.sizeDelta = new Vector2(tileW, tileH);
                card.anchoredPosition = new Vector2(x - step * .24f, y);
                // Use the same printed face atlas as the player's hand, without the source sprite's chassis.
                var atlas = _graphic?.mainTexture;
                slot.face.enabled = atlas != null && atlas != Texture2D.whiteTexture;
                slot.face.texture = atlas;
                slot.face.uvRect = V3FaceSheet.UV(wait.Face, 0);
                slot.fallback.gameObject.SetActive(!slot.face.enabled);
                if (!slot.face.enabled) slot.fallback.text = FormatFaceShortLabel(wait.Face);
                slot.count.rectTransform.sizeDelta = new Vector2(step * .5f, row);
                slot.count.rectTransform.anchoredPosition = new Vector2(x + step * .24f, y);
                slot.count.fontSize = Mathf.Min(24, step * .28f);
                slot.count.color = wait.Unseen == 0 ? new Color32(158, 167, 184, 255) : new Color32(255, 220, 149, 255);
                slot.count.text = "×" + wait.Unseen;
            }
            RefreshTenpaiVisibility();
        }
    }
}
