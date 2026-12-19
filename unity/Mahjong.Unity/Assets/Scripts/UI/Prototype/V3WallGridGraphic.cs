#nullable enable
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.UI;

namespace Mahjong.Unity.UI.Prototype
{
    /// <summary>One mesh for wall backs and outlines; the same normalized rectangles place hit targets.</summary>
    public sealed class V3WallGridGraphic : MaskableGraphic
    {
        public V3TableRenderState? State;
        public int Page;
        public Texture? FaceAtlas;
        internal HashSet<uint>? MarkPulseIds;
        internal float MarkPulseOpacity;
        internal float MarkPulseBadgeOpacity = 1f;
        internal bool MarkExpiry;
        internal int HiddenKind;
        internal int HiddenIndex = -1;
        public override Texture mainTexture => FaceAtlas != null ? FaceAtlas : Texture2D.whiteTexture;

        public static Rect LiveCell(int column, int row) =>
            new Rect(.23f + column * .061f, .83f - row * .18f - .15f, .054f, .15f);

        public static Rect SpecialCell(int cell) =>
            new Rect(.02f + (cell / 6) * .067f, .88f - (cell % 6) * .12f - .10f, .059f, .10f);

        protected override void OnPopulateMesh(VertexHelper vh)
        {
            vh.Clear();
            if (State == null) return;
            Color back = new Color(.23f, .38f, .43f, 1f);
            Color[]? palette = State.Skin.backPalette;
            if (palette != null && State.Skin.back >= 0 && State.Skin.back < palette.Length)
                back = palette[State.Skin.back];
            Color[] faces = { new Color32(255, 253, 246, 255), new Color32(212, 238, 233, 255), new Color32(33, 50, 66, 255) };
            Color[] edges = { new Color32(186, 170, 145, 255), new Color32(92, 168, 142, 255), new Color32(220, 163, 79, 255) };
            Color paper = Palette(State.Skin.facePalette, faces, State.Skin.face);
            Color edge = Palette(State.Skin.edgePalette, edges, State.Skin.edge);
            foreach (V3WallSlot slot in State.WallSlots)
            {
                if (slot.Kind == 1 && slot.Page != Page) continue;
                Rect cell = slot.Kind == 1 ? LiveCell(slot.Column, slot.Row) :
                    SpecialCell(slot.Kind == 2 ? slot.Index : 14 + slot.Index);
                if (slot.Kind == HiddenKind && slot.Index == HiddenIndex)
                {
                    Quad(vh, cell, new Color(.025f, .055f, .08f, .8f));
                    continue;
                }
                bool pulsing = slot.Marked && slot.MarkedTileId.HasValue && MarkPulseIds != null && MarkPulseIds.Contains(slot.MarkedTileId.Value);
                Color frame = slot.Selected ? new Color(.37f, 1f, 1f) : slot.Selectable ? new Color(.10f, .83f, .91f) :
                    slot.Marked ? Color.Lerp(edge, new Color(.95f, .74f, .16f), pulsing ? MarkPulseBadgeOpacity : 1f) : edge;
                if (!slot.Occupied) frame = new Color(.08f, .11f, .15f, .55f);
                Quad(vh, cell, frame);
                Rect inner = new Rect(cell.x + .002f, cell.y + .004f, cell.width - .004f, cell.height - .008f);
                bool fadingMarkFace = MarkExpiry && pulsing && !slot.FaceIndependentlyVisible && slot.Face >= 0;
                Quad(vh, inner, slot.Occupied ? (slot.Face >= 0 && !fadingMarkFace ? paper : back) : new Color(.025f, .055f, .08f, .8f));
                if (slot.Occupied && fadingMarkFace && MarkPulseBadgeOpacity > 0f)
                {
                    Color fadedPaper = paper; fadedPaper.a *= MarkPulseBadgeOpacity;
                    Quad(vh, inner, fadedPaper);
                }
                if (slot.Occupied && slot.Face >= 0 && slot.Face < V3FaceCatalog.TileTypeCount && FaceAtlas != null)
                {
                    Rect ink = new Rect(inner.x + inner.width * .12f, inner.y + inner.height * .10f, inner.width * .76f, inner.height * .80f);
                    Color inkColor = Color.white;
                    if (fadingMarkFace) inkColor.a *= MarkPulseBadgeOpacity;
                    if (inkColor.a > 0f) Quad(vh, ink, inkColor, V3FaceSheet.UV(slot.Face, Mathf.Clamp(State.Skin.face, 0, 2)));
                }
                if (slot.Marked)
                    Quad(vh, new Rect(inner.x, inner.yMax - .014f, inner.width, .014f), new Color(.95f, .74f, .16f, pulsing ? MarkPulseBadgeOpacity : 1f));
                if (pulsing && MarkPulseOpacity > 0f)
                {
                    Color glow = new Color(1f, .8f, .2f, MarkPulseOpacity);
                    Line(vh, new Vector2(cell.xMin, cell.yMin), new Vector2(cell.xMax, cell.yMin), glow);
                    Line(vh, new Vector2(cell.xMax, cell.yMin), new Vector2(cell.xMax, cell.yMax), glow);
                    Line(vh, new Vector2(cell.xMax, cell.yMax), new Vector2(cell.xMin, cell.yMax), glow);
                    Line(vh, new Vector2(cell.xMin, cell.yMax), new Vector2(cell.xMin, cell.yMin), glow);
                }
                if (slot.Selected)
                {
                    Color tick = slot.Face >= 0 && State.Skin.face != 2 ? new Color(.02f, .35f, .38f) : new Color(.5f, 1f, 1f);
                    Vector2 a = new Vector2(inner.x + inner.width * .67f, inner.y + inner.height * .73f);
                    Vector2 b = new Vector2(inner.x + inner.width * .77f, inner.y + inner.height * .64f);
                    Vector2 c = new Vector2(inner.x + inner.width * .94f, inner.y + inner.height * .86f);
                    Line(vh, a, b, tick); Line(vh, b, c, tick);
                }
            }
        }

        private void Line(VertexHelper vh, Vector2 start, Vector2 end, Color color)
        {
            Rect r = rectTransform.rect;
            Vector2 a = new Vector2(r.xMin + start.x * r.width, r.yMin + start.y * r.height);
            Vector2 b = new Vector2(r.xMin + end.x * r.width, r.yMin + end.y * r.height);
            Vector2 normal = new Vector2(-(b.y - a.y), b.x - a.x).normalized * Mathf.Max(1f, r.height * .006f);
            Vector2 white = FaceAtlas != null ? V3FaceSheet.White : Vector2.zero;
            int i = vh.currentVertCount;
            vh.AddVert(a - normal, color, white); vh.AddVert(a + normal, color, white);
            vh.AddVert(b + normal, color, white); vh.AddVert(b - normal, color, white);
            vh.AddTriangle(i, i + 1, i + 2); vh.AddTriangle(i, i + 2, i + 3);
        }

        private static Color Palette(Color[]? custom, Color[] fallback, int index) =>
            custom != null && index >= 0 && index < custom.Length ? custom[index] : fallback[Mathf.Clamp(index, 0, fallback.Length - 1)];

        private void Quad(VertexHelper vh, Rect normalized, Color color, Rect? uv = null)
        {
            Rect r = rectTransform.rect;
            float x0 = r.xMin + normalized.xMin * r.width, x1 = r.xMin + normalized.xMax * r.width;
            float y0 = r.yMin + normalized.yMin * r.height, y1 = r.yMin + normalized.yMax * r.height;
            int start = vh.currentVertCount;
            Vector2 white = FaceAtlas != null ? V3FaceSheet.White : Vector2.zero;
            vh.AddVert(new Vector3(x0, y0), color, uv.HasValue ? uv.Value.min : white);
            vh.AddVert(new Vector3(x0, y1), color, uv.HasValue ? new Vector2(uv.Value.xMin, uv.Value.yMax) : white);
            vh.AddVert(new Vector3(x1, y1), color, uv.HasValue ? uv.Value.max : white);
            vh.AddVert(new Vector3(x1, y0), color, uv.HasValue ? new Vector2(uv.Value.xMax, uv.Value.yMin) : white);
            vh.AddTriangle(start, start + 1, start + 2);
            vh.AddTriangle(start, start + 2, start + 3);
        }
    }
}
