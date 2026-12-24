#nullable enable
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.UI;

namespace Mahjong.Unity.UI.Prototype
{
    internal static class V3WallMeshPrimitives
    {
        public static readonly Color Mint = ColorHex(0x65ecd0);
        public static readonly Color TealEdge = ColorHex(0x10b8a8);
        public static readonly Color Brass = ColorHex(0xdcae65);
        public static readonly Color Gold = ColorHex(0xffd782);
        public static readonly Color InkDark = ColorHex(0x071422);
        public static readonly Color Soft = ColorHex(0xbcd3e9);

        private static readonly Color[] FallbackFaces = { ColorHex(0xfffdf6), ColorHex(0xd4eee9), ColorHex(0x213242) };
        private static readonly Color[] FallbackEdges = { ColorHex(0xbaaa91), ColorHex(0x5ca88e), ColorHex(0xdca34f) };
        private static readonly Color[] FallbackBacks = { ColorHex(0xe49a32), ColorHex(0x126455), ColorHex(0x283e81) };

        public static Color ColorHex(uint rgb, float alpha = 1f) =>
            new Color(((rgb >> 16) & 255) / 255f, ((rgb >> 8) & 255) / 255f, (rgb & 255) / 255f, alpha);

        public static Color Palette(Color[]? custom, Color[] fallback, int index) =>
            custom != null && index >= 0 && index < custom.Length
                ? custom[index]
                : fallback[Mathf.Clamp(index, 0, fallback.Length - 1)];

        public static void ResolveSkinColors(V3Appearance skin, out Color paper, out Color edge, out Color back, out Color seam)
        {
            paper = Palette(skin.facePalette, FallbackFaces, skin.face);
            edge = Palette(skin.edgePalette, FallbackEdges, skin.edge);
            back = Palette(skin.backPalette, FallbackBacks, skin.back);
            seam = Color.Lerp(edge, Color.black, 0.46f);
        }

        public static Vector2 MapPoint(Rect r, float ox, float oy, float sw, float sh, float x, float y) =>
            new Vector2(r.xMin + ((x - ox) / sw) * r.width, r.yMax - ((y - oy) / sh) * r.height);

        public static void Quad(VertexHelper vh, Rect r, float ox, float oy, float sw, float sh, Texture? atlas,
            Vector2 a, Vector2 b, Vector2 c, Vector2 d, Color topColor, Color? bottomColor = null, Rect? uv = null)
        {
            Vector2 pa = MapPoint(r, ox, oy, sw, sh, a.x, a.y);
            Vector2 pb = MapPoint(r, ox, oy, sw, sh, b.x, b.y);
            Vector2 pc = MapPoint(r, ox, oy, sw, sh, c.x, c.y);
            Vector2 pd = MapPoint(r, ox, oy, sw, sh, d.x, d.y);
            int i = vh.currentVertCount;
            Vector2 white = atlas != null ? V3FaceSheet.White : Vector2.zero;
            Color bot = bottomColor ?? topColor;
            if (uv.HasValue)
            {
                Rect u = uv.Value;
                vh.AddVert(pa, topColor, new Vector2(u.xMin, u.yMax));
                vh.AddVert(pb, topColor, u.max);
                vh.AddVert(pc, bot, new Vector2(u.xMax, u.yMin));
                vh.AddVert(pd, bot, u.min);
            }
            else
            {
                vh.AddVert(pa, topColor, white);
                vh.AddVert(pb, topColor, white);
                vh.AddVert(pc, bot, white);
                vh.AddVert(pd, bot, white);
            }
            vh.AddTriangle(i, i + 1, i + 2);
            vh.AddTriangle(i, i + 2, i + 3);
        }

        public static void Box(VertexHelper vh, Rect r, float ox, float oy, float sw, float sh, Texture? atlas,
            float x, float y, float w, float h, Color top, Color? bottom = null) =>
            Quad(vh, r, ox, oy, sw, sh, atlas,
                new Vector2(x, y), new Vector2(x + w, y), new Vector2(x + w, y + h), new Vector2(x, y + h), top, bottom);

        public static void Plate(VertexHelper vh, Rect r, float ox, float oy, float sw, float sh, Texture? atlas,
            float cx, float cy, float w, float h, float cut, Color top, Color bottom)
        {
            float c = Mathf.Min(cut, Mathf.Min(w, h) * 0.45f);
            float l = cx - w * 0.5f, rt = cx + w * 0.5f, t = cy - h * 0.5f, b = cy + h * 0.5f;
            float tRatio = h > 0.001f ? c / h : 0f;
            Color ca = Color.Lerp(top, bottom, tRatio);
            Color cz = Color.Lerp(bottom, top, tRatio);
            Quad(vh, r, ox, oy, sw, sh, atlas,
                new Vector2(l + c, t), new Vector2(rt - c, t), new Vector2(rt, t + c), new Vector2(l, t + c), top, ca);
            Quad(vh, r, ox, oy, sw, sh, atlas,
                new Vector2(l, t + c), new Vector2(rt, t + c), new Vector2(rt, b - c), new Vector2(l, b - c), ca, cz);
            Quad(vh, r, ox, oy, sw, sh, atlas,
                new Vector2(l, b - c), new Vector2(rt, b - c), new Vector2(rt - c, b), new Vector2(l + c, b), cz, bottom);
        }

        public static void Frame(VertexHelper vh, Rect r, float ox, float oy, float sw, float sh, Texture? atlas,
            float x, float y, float w, float h, float cut, Color rim, Color top, Color bottom)
        {
            float cx = x + w * 0.5f, cy = y + h * 0.5f;
            Plate(vh, r, ox, oy, sw, sh, atlas, cx, cy + 3f, w + 2f, h + 2f, cut, ColorHex(0x020816, 0.64f), ColorHex(0x020816, 0.64f));
            Plate(vh, r, ox, oy, sw, sh, atlas, cx, cy, w, h, cut, rim, Color.Lerp(rim, Color.black, 0.26f));
            Plate(vh, r, ox, oy, sw, sh, atlas, cx, cy, w - 3f, h - 3f, Mathf.Max(1f, cut - 1f), top, bottom);
        }

        public static void Diamond(VertexHelper vh, Rect r, float ox, float oy, float sw, float sh, Texture? atlas,
            float x, float y, float size, Color tint) =>
            Quad(vh, r, ox, oy, sw, sh, atlas,
                new Vector2(x, y - size), new Vector2(x + size, y), new Vector2(x, y + size), new Vector2(x - size, y), tint);

        public static void Line(VertexHelper vh, Rect r, float ox, float oy, float sw, float sh, Texture? atlas,
            Vector2 a, Vector2 b, Color color, float width = 1.2f)
        {
            Vector2 d = b - a;
            if (d.sqrMagnitude <= 0.0001f) return;
            Vector2 n = Vector2.Perpendicular(d).normalized * (width * 0.5f);
            Quad(vh, r, ox, oy, sw, sh, atlas, a - n, b - n, b + n, a + n, color);
        }

        public static void Outline(VertexHelper vh, Rect r, float ox, float oy, float sw, float sh, Texture? atlas,
            Vector2 a, Vector2 b, Vector2 c, Vector2 d, Color color, float width = 1f)
        {
            Line(vh, r, ox, oy, sw, sh, atlas, a, b, color, width);
            Line(vh, r, ox, oy, sw, sh, atlas, b, c, color, width);
            Line(vh, r, ox, oy, sw, sh, atlas, c, d, color, width);
            Line(vh, r, ox, oy, sw, sh, atlas, d, a, color, width);
        }

        public static void Motif(VertexHelper vh, Rect r, float ox, float oy, float sw, float sh, Texture? atlas,
            Vector2 center, Vector2 rx, Vector2 ry, int backSkin)
        {
            Color shine = ColorHex(0xffffff, 0.36f);
            if (backSkin == 0)
            {
                Outline(vh, r, ox, oy, sw, sh, atlas, center - rx, center - ry, center + rx, center + ry, shine, 1.15f);
            }
            else if (backSkin == 1)
            {
                Outline(vh, r, ox, oy, sw, sh, atlas,
                    center - rx - ry, center + rx - ry, center + rx + ry, center - rx + ry, shine, 1.15f);
            }
            else
            {
                Line(vh, r, ox, oy, sw, sh, atlas, center - rx, center + rx, shine, 1.15f);
                Line(vh, r, ox, oy, sw, sh, atlas, center - ry, center + ry, shine, 1.15f);
            }
        }

        public static void DrawButtonChrome(VertexHelper vh, Rect r, float ox, float oy, float sw, float sh, Texture? atlas,
            float x, float y, float w, float h, float cut, bool interactable, bool primary)
        {
            Color rim = !interactable ? ColorHex(0x4b6279) : primary ? Mint : ColorHex(0x7191ad);
            Color top = !interactable ? ColorHex(0x1a2a3b) : primary ? ColorHex(0x19786f) : ColorHex(0x294762);
            Color bot = !interactable ? ColorHex(0x101c29) : primary ? ColorHex(0x104941) : ColorHex(0x152c45);
            Frame(vh, r, ox, oy, sw, sh, atlas, x, y, w, h, cut, rim, top, bot);
        }

        public static void DrawSticks(VertexHelper vh, Rect r, float ox, float oy, float sw, float sh, Texture? atlas,
            float x, float y, float distance)
        {
            Plate(vh, r, ox, oy, sw, sh, atlas, x, y, 32f, 9f, 2f, Color.white, ColorHex(0xdfe9f1));
            Plate(vh, r, ox, oy, sw, sh, atlas, x, y, 6f, 6f, 1.7f, ColorHex(0xd42538), ColorHex(0xd42538));
            Plate(vh, r, ox, oy, sw, sh, atlas, x + distance, y, 32f, 9f, 2f, Color.white, ColorHex(0xdfe9f1));
            for (int i = 0; i < 4; i++)
                for (int j = -1; j <= 1; j += 2)
                    Plate(vh, r, ox, oy, sw, sh, atlas, x + distance - 9f + 6f * i, y + j * 2f, 2.5f, 2.5f, 0.7f, InkDark, InkDark);
        }

        public static void DrawWallTile(
            VertexHelper vh, Rect r, float ox, float oy, float sw, float sh, Texture? atlas,
            V3Appearance skin, float cx, float cy, float w, float h, int value,
            bool occupied, bool hidden, bool dim,
            bool marked, bool markPulsing, float markPulseOpacity, float markBadgeOpacity, bool expiryFadeFace,
            bool selectable, bool selected)
        {
            if (hidden)
            {
                Plate(vh, r, ox, oy, sw, sh, atlas, cx, cy, w, h, 3f, ColorHex(0x040b15, 0.86f), ColorHex(0x02070f, 0.86f));
                return;
            }
            if (!occupied)
            {
                Plate(vh, r, ox, oy, sw, sh, atlas, cx, cy, w, h, 3f, ColorHex(0x16293d, 0.65f), ColorHex(0x0d1b2a, 0.65f));
                Plate(vh, r, ox, oy, sw, sh, atlas, cx, cy, w - 3f, h - 3f, 2f, ColorHex(0x050d17, 0.88f), ColorHex(0x040911, 0.92f));
                return;
            }

            ResolveSkinColors(skin, out Color paper, out Color edge, out Color back, out Color seam);
            bool known = value >= 0;
            bool fadingMarkFace = expiryFadeFace && markPulsing && known;
            float markAlpha = markPulsing ? markBadgeOpacity : 1f;

            if (selected || selectable)
            {
                float pad = selected ? 5f : 3f;
                Color accent = selected ? ColorHex(0x6efff0) : Mint;
                Plate(vh, r, ox, oy, sw, sh, atlas, cx, cy, w + 2f * pad, h + 2f * pad, 5f, accent, Color.Lerp(accent, Color.black, 0.18f));
                Plate(vh, r, ox, oy, sw, sh, atlas, cx, cy, w + 2f, h + 2f, 3f, InkDark, InkDark);
            }
            else if (marked)
            {
                Color accent = Color.Lerp(edge, Gold, markAlpha);
                Plate(vh, r, ox, oy, sw, sh, atlas, cx, cy, w + 6f, h + 6f, 5f, accent, Color.Lerp(accent, Color.black, 0.18f));
                Plate(vh, r, ox, oy, sw, sh, atlas, cx, cy, w + 2f, h + 2f, 3f, InkDark, InkDark);
            }

            Plate(vh, r, ox, oy, sw, sh, atlas, cx, cy + 1f, w, h + 1f, 3f, seam, seam);
            Plate(vh, r, ox, oy, sw, sh, atlas, cx, cy, w, h, 3f, paper, edge);

            Color backTop = Color.Lerp(back, Color.white, 0.26f);
            Color faceTop = Color.Lerp(paper, Color.white, 0.05f);
            if (!known || fadingMarkFace)
            {
                Plate(vh, r, ox, oy, sw, sh, atlas, cx, cy - 2f, w, h - 4f, 2f, backTop, back);
                Motif(vh, r, ox, oy, sw, sh, atlas, new Vector2(cx, cy - 2f),
                    new Vector2(w * 0.20f, 0f), new Vector2(0f, (h - 4f) * 0.19f), skin.back);
            }

            if (known && (!fadingMarkFace || markBadgeOpacity > 0f))
            {
                Color topFill = faceTop;
                Color botFill = paper;
                if (fadingMarkFace)
                {
                    topFill.a *= markBadgeOpacity;
                    botFill.a *= markBadgeOpacity;
                }
                Plate(vh, r, ox, oy, sw, sh, atlas, cx, cy - 2f, w, h - 4f, 2f, topFill, botFill);
                if (value < V3FaceCatalog.TileTypeCount && atlas != null)
                {
                    float inset = 0.88f;
                    float gw = w * inset;
                    float gh = (h - 4f) * inset;
                    Color ink = Color.white;
                    if (fadingMarkFace) ink.a *= markBadgeOpacity;
                    Rect uv = V3FaceSheet.UV(value, Mathf.Clamp(skin.face, 0, 2));
                    Quad(vh, r, ox, oy, sw, sh, atlas,
                        new Vector2(cx - gw * 0.5f, cy - 2f - gh * 0.5f),
                        new Vector2(cx + gw * 0.5f, cy - 2f - gh * 0.5f),
                        new Vector2(cx + gw * 0.5f, cy - 2f + gh * 0.5f),
                        new Vector2(cx - gw * 0.5f, cy - 2f + gh * 0.5f),
                        ink, ink, uv);
                }
            }

            Box(vh, r, ox, oy, sw, sh, atlas, cx - w * 0.5f + 2f, cy - h * 0.5f, w - 4f, 1.5f, ColorHex(0xffffff, 0.5f));

            if (dim)
            {
                Plate(vh, r, ox, oy, sw, sh, atlas, cx, cy, w + 4f, h + 4f, 4f, ColorHex(0x081727, 0.63f), ColorHex(0x081727, 0.63f));
            }

            if (marked && markAlpha > 0f)
            {
                Color markGold = new Color(0.95f, 0.74f, 0.16f, markAlpha);
                float left = cx - w * 0.5f + 2f;
                float top = cy - h * 0.5f + 1.5f;
                Quad(vh, r, ox, oy, sw, sh, atlas,
                    new Vector2(left, top), new Vector2(left + 11f, top),
                    new Vector2(left, top + 11f), new Vector2(left, top + 11f), markGold);
            }

            if (markPulsing && markPulseOpacity > 0f)
            {
                Color glow = new Color(1f, 0.80f, 0.20f, markPulseOpacity);
                Vector2 tl = new Vector2(cx - w * 0.5f - 1f, cy - h * 0.5f - 1f);
                Vector2 tr = new Vector2(cx + w * 0.5f + 1f, cy - h * 0.5f - 1f);
                Vector2 br = new Vector2(cx + w * 0.5f + 1f, cy + h * 0.5f + 1f);
                Vector2 bl = new Vector2(cx - w * 0.5f - 1f, cy + h * 0.5f + 1f);
                Outline(vh, r, ox, oy, sw, sh, atlas, tl, tr, br, bl, glow, 2.2f);
            }

            if (selected)
            {
                float bx = cx + w * 0.5f - 1f;
                float by = cy - h * 0.5f + 1f;
                Diamond(vh, r, ox, oy, sw, sh, atlas, bx, by, 9.5f, Mint);
                Line(vh, r, ox, oy, sw, sh, atlas, new Vector2(bx - 4f, by), new Vector2(bx - 1f, by + 3f), InkDark, 2f);
                Line(vh, r, ox, oy, sw, sh, atlas, new Vector2(bx - 1f, by + 3f), new Vector2(bx + 4f, by - 3f), InkDark, 2f);
            }
        }
    }

    /// <summary>Compact preview tab in the same design coordinates as the wall panel.</summary>
    public sealed class V3WallTabGraphic : MaskableGraphic
    {
        public const float TabWidth = 180f, TabHeight = 35f, TabTop = 66f;

        protected override void OnPopulateMesh(VertexHelper vh)
        {
            vh.Clear();
            Rect r = rectTransform.rect;
            Color gold = V3WallMeshPrimitives.Gold;
            V3WallMeshPrimitives.Frame(vh, r, 0, 0, TabWidth, TabHeight, null,
                0, 0, TabWidth, TabHeight, 9f, V3WallMeshPrimitives.Brass,
                V3WallMeshPrimitives.ColorHex(0x203c56), V3WallMeshPrimitives.InkDark);
            V3WallMeshPrimitives.Diamond(vh, r, 0, 0, TabWidth, TabHeight, null, 20, 17, 4, gold);
            V3WallMeshPrimitives.Line(vh, r, 0, 0, TabWidth, TabHeight, null,
                new Vector2(150, 15), new Vector2(156, 21), gold, 2f);
            V3WallMeshPrimitives.Line(vh, r, 0, 0, TabWidth, TabHeight, null,
                new Vector2(156, 21), new Vector2(162, 15), gold, 2f);
        }
    }

    /// <summary>One mesh for wall frame, row bands, backs and outlines; normalized rectangles align hit targets.</summary>
    public sealed class V3WallGridGraphic : MaskableGraphic
    {
        public const float DesignWidth = 1280f;
        public const float DesignHeight = 720f;
        public const float PanelX = 42f;
        public const float PanelY = 12f;
        public const float PanelWidth = 1196f;
        public const float PanelHeight = 432f;
        public const int WallRows = 4;
        public const int WallColumnsPerPage = 12;
        public const int WallSlotsPerPage = WallRows * WallColumnsPerPage;
        public const float LiveTileWidth = 38f;
        public const float LiveTileHeight = 51f;

        public V3TableRenderState? State;
        public int Page;
        public Texture? FaceAtlas;
        public bool ShowOfferMode = true;
        public bool ModeInteractable;
        public bool PreviousInteractable;
        public bool NextInteractable;
        internal HashSet<uint>? MarkPulseIds;
        internal float MarkPulseOpacity;
        internal float MarkPulseBadgeOpacity = 1f;
        internal bool MarkExpiry;
        internal int HiddenKind;
        internal int HiddenIndex = -1;
        public int HiddenSlotKind => HiddenKind;
        public int HiddenSlotIndex => HiddenIndex;
        public override Texture mainTexture => FaceAtlas != null ? FaceAtlas : Texture2D.whiteTexture;

        public static Rect PanelNormalizedRect(float x, float y, float w, float h) =>
            new Rect((x - PanelX) / PanelWidth, 1f - (y + h - PanelY) / PanelHeight, w / PanelWidth, h / PanelHeight);

        public static void LiveCellCenter(int column, int row, out float cx, out float cy)
        {
            cx = 456f + column * 64f;
            cy = 160f + row * 69f;
        }

        public static Rect LiveCell(int column, int row)
        {
            LiveCellCenter(column, row, out float cx, out float cy);
            return PanelNormalizedRect(cx - LiveTileWidth * 0.5f, cy - LiveTileHeight * 0.5f, LiveTileWidth, LiveTileHeight);
        }

        public static void SpecialCellGeometry(int cell, out float cx, out float cy, out float w, out float h)
        {
            if (cell < 4)
            {
                cx = 108f + cell * 44f;
                cy = 259f;
                w = 34f;
                h = 40f;
                return;
            }
            if (cell < 14)
            {
                int slot = (cell - 4) / 2;
                bool ura = (cell - 4) % 2 == 1;
                cx = 94f + slot * 40f;
                cy = ura ? 195f : 131f;
                w = 34f;
                h = 40f;
                return;
            }
            int rep = cell - 14;
            cx = 108f + rep * 44f;
            cy = 323f;
            w = 34f;
            h = 40f;
        }

        public static Rect SpecialCell(int cell)
        {
            SpecialCellGeometry(cell, out float cx, out float cy, out float w, out float h);
            return PanelNormalizedRect(cx - w * 0.5f, cy - h * 0.5f, w, h);
        }

        protected override void OnPopulateMesh(VertexHelper vh)
        {
            vh.Clear();
            Rect r = rectTransform.rect;
            if (r.width <= 0.001f || r.height <= 0.001f) return;

            V3Appearance skin = State?.Skin ?? new V3Appearance();
            bool offerMode = State != null && State.HasWallOffer && ShowOfferMode;

            // Panel chrome (x42 y12 w1196 h432 in 1280x720)
            V3WallMeshPrimitives.Frame(vh, r, PanelX, PanelY, PanelWidth, PanelHeight, FaceAtlas,
                PanelX, PanelY, PanelWidth, PanelHeight, 16f,
                V3WallMeshPrimitives.Brass, V3WallMeshPrimitives.ColorHex(0x192e49), V3WallMeshPrimitives.ColorHex(0x081524));
            V3WallMeshPrimitives.Plate(vh, r, PanelX, PanelY, PanelWidth, PanelHeight, FaceAtlas,
                640f, 45f, 1185f, 55f, 11f,
                V3WallMeshPrimitives.ColorHex(0x254663), V3WallMeshPrimitives.ColorHex(0x162f48));
            V3WallMeshPrimitives.Box(vh, r, PanelX, PanelY, PanelWidth, PanelHeight, FaceAtlas,
                65f, 74f, 1150f, 1f, V3WallMeshPrimitives.Brass);

            // Title & Legend diamonds
            V3WallMeshPrimitives.Diamond(vh, r, PanelX, PanelY, PanelWidth, PanelHeight, FaceAtlas, 81f, 45f, 14f, V3WallMeshPrimitives.Brass);
            V3WallMeshPrimitives.Diamond(vh, r, PanelX, PanelY, PanelWidth, PanelHeight, FaceAtlas, 81f, 45f, 11f, V3WallMeshPrimitives.InkDark);
            V3WallMeshPrimitives.Diamond(vh, r, PanelX, PanelY, PanelWidth, PanelHeight, FaceAtlas, 81f, 45f, 6f, V3WallMeshPrimitives.Gold);

            V3WallMeshPrimitives.Diamond(vh, r, PanelX, PanelY, PanelWidth, PanelHeight, FaceAtlas, 648f, 45f, 5f, V3WallMeshPrimitives.Gold);
            if (offerMode || (State != null && State.WallRowSeat(0) >= 0))
            {
                V3WallMeshPrimitives.Diamond(vh, r, PanelX, PanelY, PanelWidth, PanelHeight, FaceAtlas, 784f, 45f, 5f, V3WallMeshPrimitives.Mint);
            }

            // Header mode & close buttons
            V3WallMeshPrimitives.DrawButtonChrome(vh, r, PanelX, PanelY, PanelWidth, PanelHeight, FaceAtlas,
                944f, 26f, 146f, 38f, 8f, ModeInteractable, primary: true);
            V3WallMeshPrimitives.DrawButtonChrome(vh, r, PanelX, PanelY, PanelWidth, PanelHeight, FaceAtlas,
                1105f, 26f, 108f, 38f, 8f, true, primary: false);

            // Left dead wall & replacement section
            V3WallMeshPrimitives.Frame(vh, r, PanelX, PanelY, PanelWidth, PanelHeight, FaceAtlas,
                62f, 87f, 224f, 338f, 10f,
                V3WallMeshPrimitives.ColorHex(0x53647b), V3WallMeshPrimitives.ColorHex(0x0b192d), V3WallMeshPrimitives.ColorHex(0x13283c));
            V3WallMeshPrimitives.Box(vh, r, PanelX, PanelY, PanelWidth, PanelHeight, FaceAtlas,
                79f, 356f, 190f, 1f, V3WallMeshPrimitives.ColorHex(0x476079));
            V3WallMeshPrimitives.DrawSticks(vh, r, PanelX, PanelY, PanelWidth, PanelHeight, FaceAtlas, 104f, 388f, 100f);

            // Main grid 4 row bands & badges
            int nextDrawSeat = State?.WallNextDrawSeat ?? -1;
            bool drawConfirmed = nextDrawSeat >= 0 && nextDrawSeat <= 3;
            for (int row = 0; row < WallRows; row++)
            {
                float cy = 160f + row * 69f;
                bool isOwnRow = State?.WallRowSeat(row) == 0;
                V3WallMeshPrimitives.Plate(vh, r, PanelX, PanelY, PanelWidth, PanelHeight, FaceAtlas,
                    757f, cy, 906f, 64f, 6f,
                    isOwnRow ? V3WallMeshPrimitives.ColorHex(0x174a4d) : V3WallMeshPrimitives.ColorHex(0x203954),
                    isOwnRow ? V3WallMeshPrimitives.ColorHex(0x0e393e) : V3WallMeshPrimitives.ColorHex(0x142b42));
                V3WallMeshPrimitives.Plate(vh, r, PanelX, PanelY, PanelWidth, PanelHeight, FaceAtlas,
                    321f, cy, 27f, 30f, 6f,
                    isOwnRow ? V3WallMeshPrimitives.Mint : V3WallMeshPrimitives.ColorHex(0x6888a2),
                    isOwnRow ? V3WallMeshPrimitives.ColorHex(0x319687) : V3WallMeshPrimitives.ColorHex(0x405f7c));
                V3WallMeshPrimitives.Plate(vh, r, PanelX, PanelY, PanelWidth, PanelHeight, FaceAtlas,
                    321f, cy, 24f, 27f, 5f,
                    isOwnRow ? V3WallMeshPrimitives.ColorHex(0x0f4747) : V3WallMeshPrimitives.ColorHex(0x10273f),
                    V3WallMeshPrimitives.InkDark);
            }

            if (State == null) return;

            int span = Mathf.Max(0, State.WallSpan);
            int pageCount = Mathf.Max(1, (span + WallSlotsPerPage - 1) / WallSlotsPerPage);
            if (pageCount > 1)
            {
                V3WallMeshPrimitives.DrawButtonChrome(vh, r, PanelX, PanelY, PanelWidth, PanelHeight, FaceAtlas,
                    865f, 403f, 110f, 30f, 6f, PreviousInteractable, primary: false);
                V3WallMeshPrimitives.DrawButtonChrome(vh, r, PanelX, PanelY, PanelWidth, PanelHeight, FaceAtlas,
                    1081f, 403f, 124f, 30f, 6f, NextInteractable, primary: false);
            }

            // Highlight first active column on page 0
            bool col0HasSlot = false;
            bool col0Row0Occupied = false;
            foreach (V3WallSlot slot in State.WallSlots)
            {
                if (slot.Kind == 1 && slot.Page == Page && slot.Column == 0)
                {
                    col0HasSlot = true;
                    if (slot.Row == 0 && slot.Occupied) col0Row0Occupied = true;
                }
            }
            if (Page == 0 && col0HasSlot)
            {
                float colX = 456f;
                V3WallMeshPrimitives.Plate(vh, r, PanelX, PanelY, PanelWidth, PanelHeight, FaceAtlas,
                    colX, 255f, 60f, 318f, 7f,
                    V3WallMeshPrimitives.ColorHex(0xf4cd7c, 0.20f), V3WallMeshPrimitives.ColorHex(0xecc875, 0.08f));
                V3WallMeshPrimitives.Box(vh, r, PanelX, PanelY, PanelWidth, PanelHeight, FaceAtlas,
                    colX - 24f, 122f, 48f, 2f, V3WallMeshPrimitives.Gold);
                if (drawConfirmed && col0Row0Occupied)
                {
                    V3WallMeshPrimitives.Quad(vh, r, PanelX, PanelY, PanelWidth, PanelHeight, FaceAtlas,
                        new Vector2(colX - 31f, 160f - 6f), new Vector2(colX - 24f, 160f),
                        new Vector2(colX - 31f, 160f + 6f), new Vector2(colX - 31f, 160f),
                        V3WallMeshPrimitives.Gold);
                }
            }

            // Render live wall & dead wall / replacement tiles
            foreach (V3WallSlot slot in State.WallSlots)
            {
                if (slot.Kind == 1 && slot.Page != Page) continue;
                float cx, cy, w, h;
                if (slot.Kind == 1)
                {
                    LiveCellCenter(slot.Column, slot.Row, out cx, out cy);
                    w = LiveTileWidth;
                    h = LiveTileHeight;
                }
                else
                {
                    int specialIdx = slot.Kind == 2 ? slot.Index : 14 + slot.Index;
                    if (specialIdx < 0 || specialIdx >= 18) continue;
                    SpecialCellGeometry(specialIdx, out cx, out cy, out w, out h);
                }

                bool hidden = slot.Kind == HiddenKind && slot.Index == HiddenIndex;
                bool pulsing = slot.Marked && slot.MarkedTileId.HasValue && MarkPulseIds != null && MarkPulseIds.Contains(slot.MarkedTileId.Value);
                bool dim = offerMode && !slot.Selectable;
                bool expiryFadeFace = MarkExpiry && !slot.FaceIndependentlyVisible;
                V3WallMeshPrimitives.DrawWallTile(
                    vh, r, PanelX, PanelY, PanelWidth, PanelHeight, FaceAtlas,
                    skin, cx, cy, w, h, slot.Face,
                    slot.Occupied, hidden, dim,
                    slot.Marked, pulsing, MarkPulseOpacity, MarkPulseBadgeOpacity, expiryFadeFace,
                    offerMode && slot.Selectable, offerMode && slot.Selected);
                if(!hidden && slot.Marked && slot.MarkedTileId.HasValue &&
                    State.MarkRounds.TryGetValue(slot.MarkedTileId.Value,out int turns))
                    V3TableGraphic.RoundDigit(cx-w/2,cy+h/2,w,turns,pulsing ? MarkPulseBadgeOpacity : 1f,
                        (x,y,bw,bh,color)=>V3WallMeshPrimitives.Box(vh,r,PanelX,PanelY,PanelWidth,PanelHeight,FaceAtlas,x,y,bw,bh,color));
            }
        }
    }

    /// <summary>Independent swap preview bar (x233 y458 w814 h102 in 1280x720) sharing exact tile rendering.</summary>
    public sealed class V3WallSwapGraphic : MaskableGraphic
    {
        public const float TrayX = 233f;
        public const float TrayY = 458f;
        public const float TrayWidth = 814f;
        public const float TrayHeight = 102f;

        public V3TableRenderState? State;
        public Texture? FaceAtlas;
        public bool ClearInteractable;
        public bool KeepInteractable;
        public bool ConfirmInteractable;
        public override Texture mainTexture => FaceAtlas != null ? FaceAtlas : Texture2D.whiteTexture;

        public static Rect TrayNormalizedRect(float x, float y, float w, float h) =>
            new Rect((x - TrayX) / TrayWidth, 1f - (y + h - TrayY) / TrayHeight, w / TrayWidth, h / TrayHeight);

        protected override void OnPopulateMesh(VertexHelper vh)
        {
            vh.Clear();
            Rect r = rectTransform.rect;
            if (r.width <= 0.001f || r.height <= 0.001f) return;

            V3WallMeshPrimitives.Frame(vh, r, TrayX, TrayY, TrayWidth, TrayHeight, FaceAtlas,
                TrayX, TrayY, TrayWidth, TrayHeight, 12f,
                V3WallMeshPrimitives.Brass, V3WallMeshPrimitives.ColorHex(0x18344e), V3WallMeshPrimitives.ColorHex(0x0a1a2b));

            // Outgoing & incoming tile sockets
            V3WallMeshPrimitives.Plate(vh, r, TrayX, TrayY, TrayWidth, TrayHeight, FaceAtlas,
                336f, 509f, 48f, 64f, 5f, V3WallMeshPrimitives.InkDark, V3WallMeshPrimitives.InkDark);
            V3WallMeshPrimitives.Plate(vh, r, TrayX, TrayY, TrayWidth, TrayHeight, FaceAtlas,
                454f, 509f, 48f, 64f, 5f, V3WallMeshPrimitives.InkDark, V3WallMeshPrimitives.InkDark);

            // Bidirectional gold swap arrows
            for (int d = -1; d <= 1; d += 2)
            {
                float ay = 509f - 5f * d;
                Vector2 tip = new Vector2(395f + 21f * d, ay);
                V3WallMeshPrimitives.Line(vh, r, TrayX, TrayY, TrayWidth, TrayHeight, FaceAtlas,
                    new Vector2(395f - 21f * d, ay), tip, V3WallMeshPrimitives.Gold, 2f);
                V3WallMeshPrimitives.Line(vh, r, TrayX, TrayY, TrayWidth, TrayHeight, FaceAtlas,
                    tip, new Vector2(tip.x - 6f * d, ay - 6f * d), V3WallMeshPrimitives.Gold, 2f);
            }

            // Tray buttons
            V3WallMeshPrimitives.DrawButtonChrome(vh, r, TrayX, TrayY, TrayWidth, TrayHeight, FaceAtlas,
                782f, 488f, 80f, 42f, 7f, ClearInteractable, primary: false);
            V3WallMeshPrimitives.DrawButtonChrome(vh, r, TrayX, TrayY, TrayWidth, TrayHeight, FaceAtlas,
                868f, 488f, 80f, 42f, 7f, KeepInteractable, primary: false);
            V3WallMeshPrimitives.DrawButtonChrome(vh, r, TrayX, TrayY, TrayWidth, TrayHeight, FaceAtlas,
                954f, 488f, 80f, 42f, 7f, ConfirmInteractable, primary: true);

            if (State == null) return;
            V3Appearance skin = State.Skin;

            if (State.WallSelectedHandFace >= 0)
            {
                V3WallMeshPrimitives.DrawWallTile(
                    vh, r, TrayX, TrayY, TrayWidth, TrayHeight, FaceAtlas,
                    skin, 336f, 509f, 38f, 52f, State.WallSelectedHandFace,
                    occupied: true, hidden: false, dim: false,
                    marked: State.WallSelectedHandMarked, markPulsing: false, markPulseOpacity: 0f, markBadgeOpacity: 1f, expiryFadeFace: false,
                    selectable: false, selected: false);
            }

            V3WallSlot? selectedTarget = null;
            foreach (V3WallSlot slot in State.WallSlots)
            {
                if (slot.Selected && slot.Selectable && slot.Occupied)
                {
                    selectedTarget = slot;
                    break;
                }
            }
            if (selectedTarget != null)
            {
                V3WallMeshPrimitives.DrawWallTile(
                    vh, r, TrayX, TrayY, TrayWidth, TrayHeight, FaceAtlas,
                    skin, 454f, 509f, 38f, 52f, selectedTarget.Face,
                    occupied: true, hidden: false, dim: false,
                    marked: selectedTarget.Marked, markPulsing: false, markPulseOpacity: 0f, markBadgeOpacity: 1f, expiryFadeFace: false,
                    selectable: true, selected: false);
            }
        }
    }

    /// <summary>Full-width backdrop behind the wall panel; fades above own hand during swap mode.</summary>
    public sealed class V3WallBackdropGraphic : MaskableGraphic
    {
        public bool Swapping;

        protected override void OnPopulateMesh(VertexHelper vh)
        {
            vh.Clear();
            Rect r = rectTransform.rect;
            if (r.width <= 0.001f || r.height <= 0.001f) return;

            Color top = new Color32(2, 9, 20, 148);
            if (!Swapping)
            {
                AddQuad(vh, r.xMin, r.yMin, r.xMax, r.yMax, top, top);
                return;
            }

            // In swap mode, this RectTransform covers y=0..565 of 720; y=0..445 solid 0.58, y=445..565 fades to 0.
            float splitY = r.yMax - (445f / 565f) * r.height;
            Color zero = new Color(top.r, top.g, top.b, 0f);
            AddQuad(vh, r.xMin, splitY, r.xMax, r.yMax, top, top);
            AddQuad(vh, r.xMin, r.yMin, r.xMax, splitY, top, zero);
        }

        private static void AddQuad(VertexHelper vh, float x0, float y0, float x1, float y1, Color topColor, Color bottomColor)
        {
            int i = vh.currentVertCount;
            vh.AddVert(new Vector3(x0, y0), bottomColor, Vector2.zero);
            vh.AddVert(new Vector3(x0, y1), topColor, Vector2.zero);
            vh.AddVert(new Vector3(x1, y1), topColor, Vector2.zero);
            vh.AddVert(new Vector3(x1, y0), bottomColor, Vector2.zero);
            vh.AddTriangle(i, i + 1, i + 2);
            vh.AddTriangle(i, i + 2, i + 3);
        }
    }
}
