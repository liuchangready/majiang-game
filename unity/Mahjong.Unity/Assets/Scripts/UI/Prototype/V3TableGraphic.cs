#nullable enable
using System;
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.UI;

namespace Mahjong.Unity.UI.Prototype
{
    /// <summary>Opt-in public mesh evidence; anonymous backs never carry an entity or face.</summary>
    public readonly struct V3PublicTileDraw
    {
        public V3PublicTileDraw(int revision, bool moving, ulong sequence, uint ordinal, int seat, int group, int slot,
            uint? entity, bool back, bool sideways, V3MotionPose pose)
        { Revision = revision; Moving = moving; Sequence = sequence; Ordinal = ordinal; Seat = seat; Group = group; Slot = slot; Entity = entity; Back = back; Sideways = sideways; Pose = pose; }
        public int Revision { get; }
        public bool Moving { get; }
        public ulong Sequence { get; }
        public uint Ordinal { get; }
        public int Seat { get; }
        public int Group { get; }
        public int Slot { get; }
        public uint? Entity { get; }
        public bool Back { get; }
        public bool Sideways { get; }
        public V3MotionPose Pose { get; }
    }

    // Single uGUI mesh. All geometry uses the 1080 x 600 top-left table coordinates.
    [RequireComponent(typeof(CanvasRenderer))]
    public sealed partial class V3TableGraphic : MaskableGraphic
    {
        public V3TableRenderState Model = new V3TableRenderState();
        public bool Perspective = true;
        public bool RenderOwnHand = true;
        internal V3MotionScheduler? Motions;
        internal HashSet<(int seat, int group)>? PendingMelds;
        internal IEnumerable<V3TableView.PendingPublicCall>? PendingCalls;
        internal Action<ulong, uint, int>? PublicCallRendered;
        internal long MotionNow;
        internal long OpeningElapsed = -1;
        internal int OpeningDealer = -1;
        internal int[]? OpeningSources;
        internal int RiichiMovingSeat = -1;
        internal long RiichiStickStart;
        internal long RiichiStickNow;
        internal int DoraFlipIndex = -1;
        internal long DoraFlipStart;
        internal long DoraFlipNow;
        internal int WinningSeat = -1;
        internal int WinningSourceSeat = -1;
        internal V3MotionPose? WinningSource;
        internal bool MotionLayer;
        internal bool HandOnlyLayer;
        internal bool HideOwnHand;
        internal V3SelectionMotion? SelectionMotion;
        internal long SelectionNow;
        internal V3PublicDrawMotion? PublicDraw;
        internal V3AnonymousKanMotion? AnonymousKan;
        internal V3MotionPose? LandingFlash;
        internal float LandingFlashOpacity;
        internal HashSet<uint>? MarkPulseIds;
        internal float MarkPulseOpacity;
        internal float MarkPulseBadgeOpacity = 1f;
        private Vector2 _motionVertexOffset;

        private Texture2D? sheet;
        private bool ownsSheet;
        private Material? tileMaterial;
        private VertexHelper mesh = null!;
        private V3Appearance Skin => Model.Skin;

        public const string TileShaderResourcePath = "TableV3/V3TableTile";
        public static readonly Rect DoraRackTableRect = new Rect(224f, 58f, 146f, 38f);

        public int LastSweepQuadCount { get; private set; }
        public int LastDoraSlotCount { get; private set; }
        public int LastMotionTileCount { get; private set; }
        public int LastMarkPulseCount { get; private set; }
        public int LastHiddenMeldGroupCount { get; private set; }
        public int LastHiddenRiverSlotCount { get; private set; }
        public Action<V3PublicTileDraw>? PublicTileDrawn { get; set; }
        public int PublicDrawRevision { get; private set; }
        private readonly Dictionary<uint, (int seat, ulong seq, uint ordinal, V3MotionPose pose)> _renderedDiscards = new Dictionary<uint, (int, ulong, uint, V3MotionPose)>();
        private readonly Dictionary<(uint tile, ulong seq, uint ordinal), int> _handoffFirstFrames = new Dictionary<(uint, ulong, uint), int>();
        internal bool TryGetRenderedDiscard(V3MotionTrack track, out V3MotionPose pose)
        {
            if (_renderedDiscards.TryGetValue(track.Plan.TileId, out var rendered) && rendered.seat == track.Plan.ScreenSeat &&
                rendered.seq == track.Plan.EventSeq && rendered.ordinal == track.Plan.EventOrdinal)
            { pose = rendered.pose; return true; }
            pose = default; return false;
        }
        internal void HoldFirstHandoffFrame(uint tile, ulong seq, uint ordinal) => _handoffFirstFrames[(tile, seq, ordinal)] = -1;
        internal void ClearHandoffFrames() { _handoffFirstFrames.Clear(); _renderedDiscards.Clear(); }
        private readonly int[] _lastOpeningSeatTiles = new int[4];
        public IReadOnlyList<int> LastOpeningSeatTiles => _lastOpeningSeatTiles;
        public int LastOpeningWallBacks { get; private set; }
        public bool LastOpeningIndicatorFaceVisible { get; private set; }
        public bool HasSweepMaterial => tileMaterial != null;

        protected override void Awake()
        {
            base.Awake();
            raycastTarget = false;
            EnsureTileMaterial();
        }

        protected override void OnEnable()
        {
            base.OnEnable();
            EnsureTileMaterial();
            EnsureCanvasShaderChannels();
        }

        protected override void OnTransformParentChanged()
        {
            base.OnTransformParentChanged();
            EnsureCanvasShaderChannels();
        }

        protected override void OnCanvasHierarchyChanged()
        {
            base.OnCanvasHierarchyChanged();
            EnsureCanvasShaderChannels();
        }

#if UNITY_EDITOR
        protected override void Reset()
        {
            base.Reset();
            raycastTarget = false;
        }
#endif

        public override Texture mainTexture => sheet != null ? sheet : Texture2D.whiteTexture;

        public void SetSweepManualPhase(float? phase)
        {
            EnsureTileMaterial();
            if (tileMaterial != null)
            {
                tileMaterial.SetFloat("_SweepManualPhase", phase.HasValue ? phase.Value : -1f);
            }
        }

        private void EnsureCanvasShaderChannels()
        {
            Canvas? targetCanvas = canvas;
            if (targetCanvas == null) return;
            const AdditionalCanvasShaderChannels required =
                AdditionalCanvasShaderChannels.TexCoord1 | AdditionalCanvasShaderChannels.TexCoord2;
            if ((targetCanvas.additionalShaderChannels & required) != required)
            {
                targetCanvas.additionalShaderChannels |= required;
            }
        }

        private void EnsureTileMaterial()
        {
            if (tileMaterial != null) return;
            Shader? shader = Resources.Load<Shader>(TileShaderResourcePath);
            if (shader == null || !shader.isSupported) return;
            tileMaterial = new Material(shader)
            {
                name = "V3TableTileSharedMaterial",
                hideFlags = HideFlags.HideAndDontSave
            };
            if (m_Material == null)
            {
                material = tileMaterial;
            }
        }

        public void Init(Sprite[] sprites)
        {
            if (ownsSheet && sheet != null) DestroyOwnedTexture(sheet);
            sheet = V3FaceSheet.Pack(sprites);
            ownsSheet = true;
            EnsureTileMaterial();
            EnsureCanvasShaderChannels();
            SetAllDirty();
        }

        public void InitTextureForTest(Texture2D texture)
        {
            if (ownsSheet && sheet != null) DestroyOwnedTexture(sheet);
            sheet = texture;
            ownsSheet = false;
            EnsureTileMaterial();
            EnsureCanvasShaderChannels();
            SetAllDirty();
        }

        internal void ShareFaceSheet(V3TableGraphic source)
        {
            if (ownsSheet && sheet != null) DestroyOwnedTexture(sheet);
            sheet = source.sheet;
            ownsSheet = false;
            SetAllDirty();
        }

        public bool TryOwnDrawFace(out V3MotionPose pose)
        {
            if (Model.Drawn < 0) { pose = default; return false; }
            return TryOwnSlotFace(Model.Hand.Count, out pose);
        }

        public bool TryOwnSlotFace(int slot, out V3MotionPose pose)
        {
            pose = default;
            Span<Vector2> points = stackalloc Vector2[6];
            if (!TryGetOwnTileOutlinePoints(slot, points)) return false;
            pose = Pose(points[5], points[2], points[3], points[4], points[0], points[1], points[3], points[4]);
            return true;
        }

        public bool TryOpponentDrawFace(int seat, out V3MotionPose pose)
        {
            pose = default;
            if (seat < 1 || seat > 3 || !Model.Public[seat].SplitDraw || Model.Public[seat].Count < 1) return false;
            int n = Model.Public[seat].Count - 1;
            Vector2 a, b, c, d;
            if (seat == 2)
            {
                float x = 755f - 26.6f * n - 38.6f;
                a = new Vector2(x, 20.5f); b = new Vector2(x + 26.6f, 20.5f);
                c = new Vector2(x + 26.6f, 50f); d = new Vector2(x, 50f);
            }
            else if (!TryComputeSideTileFaceQuad(seat, n + (seat == 1 ? .55f : 1.55f), Perspective,
                out a, out b, out c, out d)) return false;
            a = MapPoint(seat, a, Skin); b = MapPoint(seat, b, Skin);
            c = MapPoint(seat, c, Skin); d = MapPoint(seat, d, Skin);
            pose = Pose(a, b, c, d, a, b, c, d);
            return true;
        }

        public bool TryOwnRiverFace(int index, out V3MotionPose pose)
            => TryRiverFace(0, index, out pose);

        public bool TryRiverFace(int screenSeat, int index, out V3MotionPose pose)
        {
            pose = default;
            if (screenSeat < 0 || screenSeat > 3) return false;
            V3PublicSeat seat = Model.Public[screenSeat];
            if (index < 0 || index >= seat.River.Count) return false;
            int row = index / 6, first = row * 6;
            RiverRowLayout(screenSeat, row, out int visualRow, out float offset);
            offset = RiverRunOffset(offset, first, index - first, seat.Marker);
            RiverPileOrigin(screenSeat, visualRow, offset, out float u, out float y);
            Vector2 P(float x, float v, float z = 0) => MapPoint(screenSeat + 4, Project(screenSeat, x, v, z, true, Perspective), Skin);
            bool turned = index == seat.Marker - 1;
            float width = turned ? 26f : 18f, height = turned ? 18f : 26f;
            float end = (screenSeat == 1 || screenSeat == 3) ? y - 26f + height : y;
            Vector2 a = P(u, end - height), b = P(u + width, end - height);
            float depth = 2.6f * Skin.riverDepth / 100f;
            Vector2 c = P(u + width, end), d = P(u, end), bc = P(u + width, end, depth), bd = P(u, end, depth);
            Vector2 da = P(u, end - height, depth), db = P(u + width, end - height, depth);
            V3MotionPoint M(Vector2 v) => new V3MotionPoint(v.x, v.y);
            pose = new V3MotionPose(M(a), M(b), M(c), M(d), M(a), M(b), M(bc), M(bd), M(da), M(db));
            return true;
        }

        public bool TryMeldFace(int screenSeat, int groupIndex, int slot, out V3MotionPose pose)
        {
            pose = default;
            if (screenSeat < 0 || screenSeat > 3 || groupIndex < 0 || groupIndex >= Model.Public[screenSeat].Groups.Count) return false;
            V3PublicSeat seat = Model.Public[screenSeat];
            V3Group meld = seat.Groups[groupIndex];
            if (slot < 0 || slot >= meld.Values.Length || meld.Added) return false;
            float right = 0f;
            for (int i = 0; i < groupIndex; i++) right -= seat.Groups[i].Width + (screenSeat % 2 == 1 ? 27 : 10);
            float u = right - meld.Values.Length * 34f - (meld.Called < 0 ? 0f : 10f);
            for (int i = 0; i < slot; i++) u += i == meld.Called ? 44f : 34f;
            float width = slot == meld.Called ? 44f : 34f;
            float height = slot == meld.Called ? 34f : 44f;
            float thickness = 6.5f * Skin.meldDepth / 100f;
            Vector2 P(float x, float y, float z = 0) => MapPoint(screenSeat + 8, Project(screenSeat, x, y, z, false, Perspective), Skin);
            Vector2 a = P(u, -height), b = P(u + width, -height), c = P(u + width, 0), d = P(u, 0);
            Vector2 da = P(u, -height, thickness), db = P(u + width, -height, thickness);
            Vector2 bc = P(u + width, 0, thickness), bd = P(u, 0, thickness);
            V3MotionPoint M(Vector2 v) => new V3MotionPoint(v.x, v.y);
            pose = new V3MotionPose(M(a), M(b), M(c), M(d), M(a), M(b), M(bc), M(bd), M(da), M(db));
            return true;
        }

        public bool TryAddedKanFace(int screenSeat, int groupIndex, out V3MotionPose pose)
        {
            pose = default;
            if (screenSeat < 0 || screenSeat > 3 || groupIndex < 0 || groupIndex >= Model.Public[screenSeat].Groups.Count) return false;
            V3PublicSeat seat = Model.Public[screenSeat]; V3Group meld = seat.Groups[groupIndex];
            if (!meld.Added || meld.Called < 0 || meld.Called >= meld.Values.Length || meld.AddedValue < 0) return false;
            float right = 0f;
            for (int i = 0; i < groupIndex; i++) right -= seat.Groups[i].Width + (screenSeat % 2 == 1 ? 27 : 10);
            float x = right - meld.Values.Length * 34f - 10f;
            for (int i = 0; i < meld.Called; i++) x += 34f;
            const float width = 44f, height = 34f;
            float y = -height * 1.85f, thickness = 6.5f * Skin.meldDepth / 100f, zTop = -thickness * .55f;
            Vector2 P(float u, float v, float z) => MapPoint(screenSeat + 8, Project(screenSeat, u, v, z, false, Perspective), Skin);
            Vector2 a = P(x, y, zTop), b = P(x + width, y, zTop), c = P(x + width, y + height, zTop), d = P(x, y + height, zTop);
            Vector2 da = P(x, y, 0), db = P(x + width, y, 0), bc = P(x + width, y + height, 0), bd = P(x, y + height, 0);
            V3MotionPoint M(Vector2 v) => new V3MotionPoint(v.x, v.y);
            pose = new V3MotionPose(M(a), M(b), M(c), M(d), M(a), M(b), M(bc), M(bd), M(da), M(db));
            return true;
        }

        private static V3MotionPose Pose(Vector2 a, Vector2 b, Vector2 c, Vector2 d,
            Vector2 topA, Vector2 topB, Vector2 bottomC, Vector2 bottomD) =>
            new V3MotionPose(new V3MotionPoint(a.x, a.y),
                new V3MotionPoint(b.x, b.y), new V3MotionPoint(c.x, c.y),
                new V3MotionPoint(d.x, d.y), new V3MotionPoint(topA.x, topA.y),
                new V3MotionPoint(topB.x, topB.y), new V3MotionPoint(bottomC.x, bottomC.y),
                new V3MotionPoint(bottomD.x, bottomD.y));

        protected override void OnDestroy()
        {
            if (tileMaterial != null)
            {
                if (m_Material == tileMaterial)
                {
                    material = null;
                }
                DestroyOwnedObject(tileMaterial);
                tileMaterial = null;
            }
            if (ownsSheet && sheet != null) DestroyOwnedTexture(sheet);
            sheet = null;
            ownsSheet = false;
            base.OnDestroy();
        }

        private static void DestroyOwnedTexture(Texture2D texture) => DestroyOwnedObject(texture);

        private static void DestroyOwnedObject(UnityEngine.Object obj)
        {
            if (Application.isPlaying) Destroy(obj);
            else DestroyImmediate(obj);
        }

        private static Color C(uint rgb, float alpha = 1) =>
            new Color(((rgb >> 16) & 255) / 255f, ((rgb >> 8) & 255) / 255f, (rgb & 255) / 255f, alpha);

        private static readonly Color[] DefaultFaces = { C(0xfffdf6), C(0xd4eee9), C(0x213242) };
        private static readonly Color[] DefaultBacks = { C(0xe49a32), C(0x126455), C(0x283e81) };
        private static readonly Color[] DefaultEdges = { C(0xbaaa91), C(0x5ca88e), C(0xdca34f) };

        private Color Paper => PaletteColor(Skin.facePalette, DefaultFaces, Skin.face);
        private Color Back => PaletteColor(Skin.backPalette, DefaultBacks, Skin.back);
        private Color Edge => PaletteColor(Skin.edgePalette, DefaultEdges, Skin.edge);
        private Color Seam => Color.Lerp(Edge, Color.black, .46f);

        private static Color PaletteColor(Color[]? custom, Color[] fallback, int index)
        {
            Color[] source = custom != null && custom.Length > 0 ? custom : fallback;
            int clamped = Mathf.Clamp(index, 0, source.Length - 1);
            return source[clamped];
        }

        private static readonly Color Gold = C(0xffd782), Shadow = C(0x081326, .58f);
        private static readonly Color PreselectCyan = new Color(0.24f, 0.88f, 0.96f, 0.95f);
        private static readonly Color MarkAmber = new Color(1f, 0.78f, 0.18f, 0.92f);
        private static readonly Vector2[] Anchors =
        {
            // End own melds beside the drawn tile boundary, clear of the skill dock.
            new Vector2(891, 566), new Vector2(32, 519), new Vector2(228, 18), new Vector2(882, 10)
        };
        private static readonly Vector2[] Homes =
        {
            new Vector2(540, 550), new Vector2(162, 185), new Vector2(540, 32), new Vector2(960, 314),
            new Vector2(540, 350), new Vector2(390, 265), new Vector2(540, 180), new Vector2(690, 265),
            Anchors[0], Anchors[1], Anchors[2], Anchors[3]
        };

        public const float TableDesignWidth = 1080f;
        public const float TableDesignHeight = 600f;
        public const float OwnHandStartX = 122f;
        public const float OwnHandBaseY = 506f;
        public const float OwnTileWidth = 54f;
        public const float OwnTileHeight = 86f;
        public const float OwnTileCap = 6f;
        public const float OwnDrawnGap = 12f;
        public const float OwnSelectedLift = 9f;

        private int group = -1;
        private Vector2 Map(Vector2 p) => MapPoint(group, p, Skin);

        public static Vector2 MapPoint(int groupIndex, Vector2 p, V3Appearance? skin)
        {
            if (groupIndex < 0 || skin == null ||
                skin.scales == null || skin.scales.Length <= groupIndex ||
                skin.offsets == null || skin.offsets.Length <= groupIndex)
            {
                return p;
            }

            return Homes[groupIndex] + (p - Homes[groupIndex]) * skin.scales[groupIndex] + skin.offsets[groupIndex];
        }

        public static bool TryComputeOwnTileOutline(
            int slotIndex,
            int handCount,
            bool hasDrawn,
            int selectedSlot,
            out Vector2 topLeft,
            out Vector2 topRight,
            out Vector2 faceRight,
            out Vector2 faceLeft,
            out Vector2 baseRight,
            out Vector2 baseLeft)
        {
            topLeft = default;
            topRight = default;
            faceRight = default;
            faceLeft = default;
            baseRight = default;
            baseLeft = default;
            if (slotIndex < 0) return false;

            float x;
            if (slotIndex < handCount)
            {
                x = OwnHandStartX + slotIndex * OwnTileWidth;
            }
            else if (hasDrawn && slotIndex == handCount)
            {
                x = OwnHandStartX + handCount * OwnTileWidth + OwnDrawnGap;
            }
            else
            {
                return false;
            }

            bool lifted = selectedSlot == slotIndex;
            float y = lifted ? OwnHandBaseY - OwnSelectedLift : OwnHandBaseY;
            float xEnd = x + OwnTileWidth;
            topLeft = new Vector2(x + (540f - x) * OwnTileCap / 1450f, y);
            topRight = new Vector2(xEnd + (540f - xEnd) * OwnTileCap / 1450f, y);
            faceLeft = new Vector2(x, y + OwnTileCap);
            faceRight = new Vector2(xEnd, y + OwnTileCap);
            baseLeft = new Vector2(x, y + OwnTileHeight);
            baseRight = new Vector2(xEnd, y + OwnTileHeight);
            return true;
        }

        public static bool TryComputeOwnTileTableRect(
            int slotIndex,
            int handCount,
            bool hasDrawn,
            int selectedSlot,
            out Rect tableRect)
        {
            if (!TryComputeOwnTileOutline(
                    slotIndex, handCount, hasDrawn, selectedSlot,
                    out Vector2 topLeft, out Vector2 topRight, out Vector2 faceRight,
                    out Vector2 faceLeft, out Vector2 baseRight, out Vector2 baseLeft))
            {
                tableRect = default;
                return false;
            }

            float minX = Mathf.Min(Mathf.Min(topLeft.x, faceLeft.x), baseLeft.x);
            float maxX = Mathf.Max(Mathf.Max(topRight.x, faceRight.x), baseRight.x);
            float minY = Mathf.Min(topLeft.y, topRight.y);
            float maxY = Mathf.Max(baseLeft.y, baseRight.y);
            tableRect = Rect.MinMaxRect(minX, minY, maxX, maxY);
            return true;
        }

        public bool TryGetOwnTileOutlinePoints(int slotIndex, Span<Vector2> tablePolygon, bool applySkinTransform = true)
        {
            if (applySkinTransform && tablePolygon.Length >= 6 && Motions != null)
            {
                foreach (V3MotionTrack track in Motions.Tracks)
                {
                    if ((track.Plan.Kind != V3MotionKind.Draw && track.Plan.Kind != V3MotionKind.RinshanDraw && track.Plan.Kind != V3MotionKind.HandReorder && track.Plan.Kind != V3MotionKind.BeamIn && track.Plan.Kind != V3MotionKind.SleeveDraw && track.Plan.Kind != V3MotionKind.SleeveRinshan) ||
                        track.Plan.RiverIndex != slotIndex) continue;
                    V3MotionSample sample = track.Sample(MotionNow);
                    if (!sample.DynamicOwnsTile) break;
                    V3MotionPose p = sample.Pose;
                    tablePolygon[0] = new Vector2(p.TopA.X, p.TopA.Y);
                    tablePolygon[1] = new Vector2(p.TopB.X, p.TopB.Y);
                    tablePolygon[2] = new Vector2(p.B.X, p.B.Y);
                    tablePolygon[3] = new Vector2(p.C.X, p.C.Y);
                    tablePolygon[4] = new Vector2(p.D.X, p.D.Y);
                    tablePolygon[5] = new Vector2(p.A.X, p.A.Y);
                    return true;
                }
            }
            if (tablePolygon.Length < 6 ||
                !TryComputeOwnTileOutline(
                    slotIndex, Model.Hand.Count, Model.Drawn >= 0, SelectionMotion == null ? Model.Selected : -1,
                    out Vector2 topLeft, out Vector2 topRight, out Vector2 faceRight,
                    out Vector2 faceLeft, out Vector2 baseRight, out Vector2 baseLeft))
            {
                return false;
            }

            if (SelectionMotion != null)
            {
                float lift = SelectionMotion.Lift(slotIndex, SelectionNow);
                var delta = new Vector2(0, lift);
                topLeft -= delta; topRight -= delta; faceRight -= delta; faceLeft -= delta;
                baseRight -= delta; baseLeft -= delta;
            }

            // Hexagonal silhouette shared identically with Standing() mesh generation.
            if (applySkinTransform)
            {
                topLeft = MapPoint(0, topLeft, Skin);
                topRight = MapPoint(0, topRight, Skin);
                faceRight = MapPoint(0, faceRight, Skin);
                baseRight = MapPoint(0, baseRight, Skin);
                baseLeft = MapPoint(0, baseLeft, Skin);
                faceLeft = MapPoint(0, faceLeft, Skin);
            }

            tablePolygon[0] = topLeft;
            tablePolygon[1] = topRight;
            tablePolygon[2] = faceRight;
            tablePolygon[3] = baseRight;
            tablePolygon[4] = baseLeft;
            tablePolygon[5] = faceLeft;
            return true;
        }

        public bool TryGetOwnTileTableRect(int slotIndex, out Rect tableRect, bool applySkinTransform = true)
        {
            Span<Vector2> poly = stackalloc Vector2[6];
            if (!TryGetOwnTileOutlinePoints(slotIndex, poly, applySkinTransform))
            {
                tableRect = default;
                return false;
            }

            float minX = poly[0].x, maxX = poly[0].x, minY = poly[0].y, maxY = poly[0].y;
            for (int i = 1; i < 6; i++)
            {
                if (poly[i].x < minX) minX = poly[i].x;
                if (poly[i].x > maxX) maxX = poly[i].x;
                if (poly[i].y < minY) minY = poly[i].y;
                if (poly[i].y > maxY) maxY = poly[i].y;
            }
            tableRect = Rect.MinMaxRect(minX, minY, maxX, maxY);
            return true;
        }

        public bool TryGetOwnTileNormalizedAnchors(int slotIndex, out Vector2 anchorMin, out Vector2 anchorMax)
        {
            if (!TryGetOwnTileTableRect(slotIndex, out Rect tableRect, applySkinTransform: true))
            {
                anchorMin = Vector2.zero;
                anchorMax = Vector2.zero;
                return false;
            }

            anchorMin = new Vector2(tableRect.xMin / TableDesignWidth, 1f - tableRect.yMax / TableDesignHeight);
            anchorMax = new Vector2(tableRect.xMax / TableDesignWidth, 1f - tableRect.yMin / TableDesignHeight);
            return true;
        }

        private static bool PointInOwnTilePolygon(Vector2 pt, ReadOnlySpan<Vector2> poly)
        {
            if (poly.Length < 6) return false;
            // Own-hand silhouette can be slightly reflex at faceLeft/faceRight under perspective cap slant;
            // splitting along faceLeft..faceRight into cap [0,1,2,5] and face [5,2,3,4] yields two convex quads.
            Span<Vector2> cap = stackalloc Vector2[4] { poly[0], poly[1], poly[2], poly[5] };
            if (PointInConvexPolygon(pt, cap)) return true;
            Span<Vector2> face = stackalloc Vector2[4] { poly[5], poly[2], poly[3], poly[4] };
            return PointInConvexPolygon(pt, face);
        }

        private static bool PointInConvexPolygon(Vector2 pt, ReadOnlySpan<Vector2> poly)
        {
            bool hasPos = false;
            bool hasNeg = false;
            for (int i = 0; i < poly.Length; i++)
            {
                Vector2 a = poly[i];
                Vector2 b = poly[(i + 1) % poly.Length];
                float cross = (b.x - a.x) * (pt.y - a.y) - (b.y - a.y) * (pt.x - a.x);
                if (cross > 0.0001f) hasPos = true;
                else if (cross < -0.0001f) hasNeg = true;
                if (hasPos && hasNeg) return false;
            }
            return true;
        }

        private bool TryScreenToTablePoint(Vector2 screenPoint, Camera? eventCamera, out Vector2 tablePoint)
        {
            tablePoint = default;
            if (!RectTransformUtility.ScreenPointToLocalPointInRectangle(rectTransform, screenPoint, eventCamera, out Vector2 local))
            {
                return false;
            }

            Rect r = rectTransform.rect;
            if (r.width <= 0.001f || r.height <= 0.001f) return false;

            float tableX = (local.x - r.xMin) * TableDesignWidth / r.width;
            float tableY = (r.yMax - local.y) * TableDesignHeight / r.height;
            tablePoint = new Vector2(tableX, tableY);
            return true;
        }

        public bool IsPointInsideOwnTileScreenPoint(int slotIndex, Vector2 screenPoint, Camera? eventCamera)
        {
            if (!RenderOwnHand) return false;
            if (!TryScreenToTablePoint(screenPoint, eventCamera, out Vector2 pt)) return false;

            int n = Model.Hand.Count;
            int total = n + (Model.Drawn >= 0 ? 1 : 0);
            if (slotIndex < 0 || slotIndex >= total) return false;

            Span<Vector2> poly = stackalloc Vector2[6];
            if (!TryGetOwnTileOutlinePoints(slotIndex, poly, applySkinTransform: true) ||
                !PointInOwnTilePolygon(pt, poly))
            {
                return false;
            }

            // A lifted selected tile always takes visual/hit precedence if its cap/base skirts an adjacent tile's bounding region.
            if (Model.Selected >= 0 && Model.Selected < total && Model.Selected != slotIndex)
            {
                Span<Vector2> selPoly = stackalloc Vector2[6];
                if (TryGetOwnTileOutlinePoints(Model.Selected, selPoly, applySkinTransform: true) &&
                    PointInOwnTilePolygon(pt, selPoly))
                {
                    return false;
                }
            }

            return true;
        }

        public bool IsPointInsideOpponentAnchorScreenPoint(int screenSeat, Vector2 screenPoint, Camera? eventCamera)
        {
            if (screenSeat < 1 || screenSeat > 3) return false;
            V3PublicSeat seat = Model.Public[screenSeat];
            if (!Model.HasBoardData || seat.KnownHandTileIds.Count == 0) return false;
            if (!TryScreenToTablePoint(screenPoint, eventCamera, out Vector2 pt)) return false;

            if (TryGetOpponentHandTableRect(screenSeat, out Rect handRect, padding: 6f) && handRect.Contains(pt))
            {
                return true;
            }

            Vector2 windCenter = MapPoint(groupIndex: -1, WindPoint(screenSeat), Skin);
            return (pt - windCenter).sqrMagnitude <= 22f * 22f;
        }

        public bool TryGetOpponentHandTableRect(int screenSeat, out Rect tableRect, float padding = 0f)
        {
            tableRect = default;
            if (screenSeat < 1 || screenSeat > 3) return false;
            V3PublicSeat seat = Model.Public[screenSeat];
            if (seat.Count <= 0) return false;

            bool hasDraw = seat.SplitDraw && seat.Count > 0;
            int n = Math.Max(0, seat.Count - (hasDraw ? 1 : 0));

            if (screenSeat == 2)
            {
                const float w = 26.6f;
                const float h = 36f;
                const float y = 14f;
                float mainStart = 755f - w * n;
                float minX = hasDraw ? (mainStart - 38.6f) : mainStart;
                float maxX = mainStart + w * n;
                Vector2 p0 = MapPoint(2, new Vector2(minX, y), Skin);
                Vector2 p1 = MapPoint(2, new Vector2(maxX, y + h), Skin);
                tableRect = Rect.MinMaxRect(
                    Mathf.Min(p0.x, p1.x) - padding,
                    Mathf.Min(p0.y, p1.y) - padding,
                    Mathf.Max(p0.x, p1.x) + padding,
                    Mathf.Max(p0.y, p1.y) + padding);
                return true;
            }

            float minSx = float.MaxValue, maxSx = float.MinValue, minSy = float.MaxValue, maxSy = float.MinValue;
            void Expand(float slotCoord)
            {
                Vector2[] corners =
                {
                    SidePoint(screenSeat, slotCoord, -10.5f, 0f, Perspective),
                    SidePoint(screenSeat, slotCoord, 4.3f, 13.5f, Perspective)
                };
                for (int k = 0; k < corners.Length; k++)
                {
                    Vector2 mp = MapPoint(screenSeat, corners[k], Skin);
                    if (mp.x < minSx) minSx = mp.x;
                    if (mp.x > maxSx) maxSx = mp.x;
                    if (mp.y < minSy) minSy = mp.y;
                    if (mp.y > maxSy) maxSy = mp.y;
                }
            }

            if (n > 0)
            {
                Expand(0f);
                Expand(n);
            }
            if (hasDraw)
            {
                Expand(n + 0.55f);
                Expand(n + 1.55f);
            }

            if (minSx > maxSx) return false;
            tableRect = Rect.MinMaxRect(minSx - padding, minSy - padding, maxSx + padding, maxSy + padding);
            return true;
        }

        public bool TryGetOpponentAnchorNormalizedPoint(int screenSeat, out Vector2 normalizedAnchor)
        {
            normalizedAnchor = new Vector2(0.5f, 0.5f);
            if (!TryGetOpponentHandTableRect(screenSeat, out Rect r, padding: 0f))
            {
                return false;
            }

            float tx = screenSeat switch
            {
                1 => r.xMax + 10f,
                3 => r.xMin - 10f,
                _ => r.center.x
            };
            float ty = screenSeat switch
            {
                2 => r.yMax + 10f,
                _ => r.center.y
            };
            normalizedAnchor = new Vector2(
                Mathf.Clamp01(tx / TableDesignWidth),
                Mathf.Clamp01(1f - ty / TableDesignHeight));
            return true;
        }

        public static bool TryComputeSideTileFaceQuad(
            int seat,
            float slotIndex,
            bool usePerspective,
            out Vector2 a,
            out Vector2 b,
            out Vector2 c,
            out Vector2 d)
        {
            if (seat != 1 && seat != 3)
            {
                a = b = c = d = Vector2.zero;
                return false;
            }

            bool left = seat == 1;
            float i = slotIndex;
            float iNext = left ? i + 1f : i - 1f;
            Vector2 A(float p) => SidePoint(seat, p, 0f, 0f, usePerspective);
            Vector2 F(float p) => SidePoint(seat, p, 4.3f, 13.5f, usePerspective);

            if (left)
            {
                a = A(iNext);
                b = A(i);
                c = F(i);
                d = F(iNext);
            }
            else
            {
                a = A(i);
                b = A(iNext);
                c = F(iNext);
                d = F(i);
            }
            return true;
        }

        public bool TryHitTestOwnTile(Vector2 screenPoint, Camera? eventCamera, out int slotIndex)
        {
            slotIndex = -1;
            if (!RenderOwnHand) return false;
            if (!TryScreenToTablePoint(screenPoint, eventCamera, out Vector2 pt)) return false;

            int n = Model.Hand.Count;
            int total = n + (Model.Drawn >= 0 ? 1 : 0);
            Span<Vector2> poly = stackalloc Vector2[6];
            if (Model.Selected >= 0 && Model.Selected < total &&
                TryGetOwnTileOutlinePoints(Model.Selected, poly, applySkinTransform: true) &&
                PointInOwnTilePolygon(pt, poly))
            {
                slotIndex = Model.Selected;
                return true;
            }

            for (int i = 0; i < total; i++)
            {
                if (i == Model.Selected) continue;
                if (TryGetOwnTileOutlinePoints(i, poly, applySkinTransform: true) &&
                    PointInOwnTilePolygon(pt, poly))
                {
                    slotIndex = i;
                    return true;
                }
            }

            return false;
        }

        private Rect screen;

        private void Vert(Vector2 p, Color tint, Vector2 uv, Vector2 uv1 = default, Vector2 uv2 = default)
        {
            p = Map(p) + _motionVertexOffset;
            var vert = UIVertex.simpleVert;
            vert.position = new Vector3(screen.xMin + p.x * screen.width / 1080f, screen.yMax - p.y * screen.height / 600f, 0f);
            vert.color = tint;
            vert.uv0 = uv;
            vert.uv1 = uv1;
            vert.uv2 = uv2;
            mesh.AddVert(vert);
        }

        private bool IsShinyTile(int tile)
        {
            if (V3DoraRules.IsRedFiveFace(tile)) return true;
            int target = V3DoraRules.ToBaseFaceIndex(tile);
            if (target < 0) return false;
            for (int i = 0; i < Model.DoraIndicators.Count; i++)
                if (DoraFaceVisible(i) &&
                    V3DoraRules.DeriveDoraBaseFace(Model.DoraIndicators[i]) == target) return true;
            return false;
        }

        private bool DoraFaceVisible(int index)
        {
            int firstPending = -1;
            if (PendingCalls != null) foreach (var pending in PendingCalls)
                if (pending.Dora && (firstPending < 0 || pending.Slot < firstPending)) firstPending = pending.Slot;
            return V3ConfirmedDoraVisibility.IsVisible(index, DoraFlipIndex, DoraFlipNow - DoraFlipStart, firstPending);
        }

        private void SweepQuad(Vector2 a, Vector2 b, Vector2 c, Vector2 d, bool rotated = false, float intensity = 1f)
        {
            int i = mesh.currentVertCount;
            var white = V3FaceSheet.White;
            var tint = new Color(1f, 1f, 1f, Mathf.Clamp01(intensity));
            var sweepFlag = new Vector2(1f, 0f);
            if (rotated)
            {
                Vert(a, tint, white, new Vector2(1f, 1f), sweepFlag);
                Vert(b, tint, white, new Vector2(1f, 0f), sweepFlag);
                Vert(c, tint, white, new Vector2(0f, 0f), sweepFlag);
                Vert(d, tint, white, new Vector2(0f, 1f), sweepFlag);
            }
            else
            {
                Vert(a, tint, white, new Vector2(0f, 1f), sweepFlag);
                Vert(b, tint, white, new Vector2(1f, 1f), sweepFlag);
                Vert(c, tint, white, new Vector2(1f, 0f), sweepFlag);
                Vert(d, tint, white, new Vector2(0f, 0f), sweepFlag);
            }
            mesh.AddTriangle(i, i + 1, i + 2);
            mesh.AddTriangle(i, i + 2, i + 3);
            LastSweepQuadCount++;
        }

        private void Quad(Vector2 a, Vector2 b, Vector2 c, Vector2 d, Color tint, Color? lower = null, int tile = -1)
        {
            int i = mesh.currentVertCount;
            if (tile >= 0)
            {
                Rect uv = V3FaceSheet.UV(tile, Skin.face);
                Vert(a, tint, new Vector2(uv.xMin, uv.yMax));
                Vert(b, tint, uv.max);
                Vert(c, tint, new Vector2(uv.xMax, uv.yMin));
                Vert(d, tint, uv.min);
            }
            else
            {
                var white = V3FaceSheet.White;
                Vert(a, tint, white);
                Vert(b, tint, white);
                Vert(c, lower ?? tint, white);
                Vert(d, lower ?? tint, white);
            }
            mesh.AddTriangle(i, i + 1, i + 2);
            mesh.AddTriangle(i, i + 2, i + 3);
        }

        private void Box(float x, float y, float w, float h, Color color, Color? lower = null) =>
            Quad(new Vector2(x, y), new Vector2(x + w, y), new Vector2(x + w, y + h), new Vector2(x, y + h), color, lower);

        private float _lineFeatherScale = 1f;
        private void Line(Vector2 a, Vector2 b, Color color, float width = 1)
        {
            Vector2 normal = Vector2.Perpendicular(b - a).normalized;
            var n = normal * (width * .5f);
            Quad(a - n, b - n, b + n, a + n, color);
            // Feather both sides, including the outer contour of diagonal strips.
            var fade = new Color(color.r, color.g, color.b, 0);
            var m = n + normal * (.65f * _lineFeatherScale);
            Quad(a + n, b + n, b + m, a + m, color, fade);
            Quad(a - n, b - n, b - m, a - m, color, fade);
        }

        private void Outline(Vector2 a, Vector2 b, Vector2 c, Vector2 d, Color color, float w = .65f)
        {
            Line(a, b, color, w);
            Line(b, c, color, w);
            Line(c, d, color, w);
            Line(d, a, color, w);
        }

        private void Glyph(Vector2 a, Vector2 b, Vector2 c, Vector2 d, int tile, bool side = false, Color? tint = null)
        {
            Vector2 center = (a + b + c + d) * .25f;
            if (tile < 0)
            {
                Motif(center, (b - a) * .2f, (d - a) * .19f);
                return;
            }
            float f = .89f;
            a = Vector2.Lerp(center, a, f);
            b = Vector2.Lerp(center, b, f);
            c = Vector2.Lerp(center, c, f);
            d = Vector2.Lerp(center, d, f);
            Color ink = tint ?? Color.white;
            if (side) Quad(d, a, b, c, ink, null, tile);
            else Quad(a, b, c, d, ink, null, tile);
        }

        private void Motif(Vector2 p, Vector2 x, Vector2 y)
        {
            Color shine = C(0xffffff, .24f);
            if (Skin.back == 0) Outline(p - x, p - y, p + x, p + y, shine, .5f);
            else if (Skin.back == 1) Outline(p - x - y, p + x - y, p + x + y, p - x + y, shine, .55f);
            else
            {
                Line(p - x, p + x, shine);
                Line(p - y, p + y, shine);
            }
        }

        private void Standing(
            float x,
            float y,
            int count,
            bool hidden,
            int slot = 0,
            bool lifted = false,
            int? overrideTile = null,
            bool disabled = false,
            IReadOnlyList<int>? knownSlotFaces = null,
            bool markedOverride = false,
            bool preselectedOverride = false)
        {
            if (count <= 0) return;
            float w = hidden ? 26.6f : OwnTileWidth, h = hidden ? 36 : OwnTileHeight, cap = hidden ? 6.5f : OwnTileCap, end = x + w * count;
            Color surface = hidden
                ? Back
                : (disabled ? Color.Lerp(Paper, new Color(0.50f, 0.54f, 0.60f, 1f), 0.45f) : Paper);
            Color frontCap = Color.Lerp(Edge, Color.white, .86f);
            Color backCap = Back;
            if (!hidden && disabled)
            {
                frontCap = Color.Lerp(frontCap, new Color(0.55f, 0.58f, 0.62f, 1f), 0.35f);
                backCap = Color.Lerp(backCap, new Color(0.45f, 0.45f, 0.45f, 1f), 0.30f);
            }
            Color glyphTint = (!hidden && disabled) ? new Color(0.62f, 0.65f, 0.70f, 1f) : Color.white;
            Vector2 Top(float u) => new Vector2(u + (540 - u) * cap / 1450, y);
            Vector2 Face(float u) => new Vector2(u, y + cap);
            Vector2 Base(float u) => new Vector2(u, y + h);

            DrawStandingShadow(new Vector2(x + 1, y + 4), new Vector2(end + 1, y + 4),
                new Vector2(end + 1, y + 4 + h), new Vector2(x + 1, y + 4 + h), 1f);
            if (hidden)
            {
                Quad(Top(x), Top(end), Face(end), Face(x), Color.Lerp(Edge, Color.white, .84f), Edge);
                Quad(Face(x), Face(end), Base(end), Base(x), surface, Color.Lerp(surface, Color.black, .065f));
                Line(Top(x), Top(end), C(0xffffff, .65f), .8f);
                Line(Face(x), Face(end), C(0xffffff, .6f), 1);
            }
            else
            {
                // Own standing hand top edge: back side yellow (Back), player-facing side white (Paper/Edge+white).
                Vector2 Mid(float u) => Vector2.Lerp(Top(u), Face(u), .4f);
                Quad(Top(x), Top(end), Mid(end), Mid(x), backCap, Color.Lerp(backCap, Seam, .22f));
                Quad(Mid(x), Mid(end), Face(end), Face(x), frontCap, surface);
                Quad(Face(x), Face(end), Base(end), Base(x), surface, Color.Lerp(surface, Color.black, .065f));
                Line(Top(x), Top(end), Color.Lerp(backCap, Seam, .35f), .8f);
                Line(Face(x), Face(end), C(0xffffff, .6f), 1);
            }
            Line(Base(x), Base(end), Seam, 1);

            for (int j = 0; j <= count; j++)
            {
                float u = x + w * j;
                if (j == count)
                {
                    Line(Top(u), Face(u), Seam, .64f);
                    Line(Face(u), Base(u), Seam, hidden ? .76f : 1.12f);
                    break;
                }

                int key = slot + j;
                if (hidden)
                {
                    int knownFace = (knownSlotFaces != null && key >= 0 && key < knownSlotFaces.Count)
                        ? knownSlotFaces[key]
                        : -1;
                    if (knownFace >= 0)
                    {
                        Vector2 fa = Face(u) + new Vector2(1.1f, 1.1f);
                        Vector2 fb = Face(u + w) + new Vector2(-1.1f, 1.1f);
                        Vector2 fc = Base(u + w) + new Vector2(-1.1f, -1.1f);
                        Vector2 fd = Base(u) + new Vector2(1.1f, -1.1f);
                        Color baseVeil = Color.Lerp(Paper, Color.white, 0.35f);
                        Color veilTop = new Color(baseVeil.r, baseVeil.g, baseVeil.b, 0.74f);
                        Color veilBot = new Color(baseVeil.r * 0.92f, baseVeil.g * 0.92f, baseVeil.b * 0.92f, 0.74f);
                        Quad(fa, fb, fc, fd, veilTop, veilBot);
                        Glyph(fa, fb, fc, fd, knownFace, side: false, tint: new Color(1f, 1f, 1f, 0.92f));
                        Outline(fa, fb, fc, fd, new Color(MarkAmber.r, MarkAmber.g, MarkAmber.b, 0.82f), 1.15f);
                    }
                    else
                    {
                        Motif(new Vector2(u + w / 2, y + 21), Vector2.right * 5, Vector2.up * 5);
                    }
                }
                else
                {
                    int value = overrideTile ?? (key < Model.Hand.Count ? Model.Hand[key] : -1);
                    Vector2 fa = Face(u);
                    Vector2 fb = Face(u + w);
                    Vector2 fc = Base(u + w);
                    Vector2 fd = Base(u);
                    bool shiny = IsShinyTile(value);
                    if (shiny)
                    {
                        Color shinyFace = Color.Lerp(surface, new Color(0.82f, 0.86f, 0.92f, 1f), 0.36f);
                        Quad(fa, fb, fc, fd, shinyFace, Color.Lerp(shinyFace, Color.black, .065f));
                    }

                    bool isPreselected = preselectedOverride ||
                                         (!overrideTile.HasValue && key >= 0 && key < Model.HandPreselected.Count && Model.HandPreselected[key]);
                    bool isMarked = markedOverride ||
                                    (!overrideTile.HasValue && key >= 0 && key < Model.HandMarked.Count && Model.HandMarked[key]);

                    Glyph(fa, fb, fc, fd, value, side: false, tint: glyphTint);
                    if (shiny)
                    {
                        SweepQuad(fa, fb, fc, fd, rotated: false, intensity: disabled ? 0.55f : 1f);
                    }

                    if (isPreselected)
                    {
                        Quad(fa, fb, fc, fd, new Color(PreselectCyan.r, PreselectCyan.g, PreselectCyan.b, 0.20f));
                        Outline(Top(u), Top(u + w), Base(u + w), Base(u), PreselectCyan, 2.0f);
                    }
                    else if (isMarked)
                    {
                        uint? id = overrideTile.HasValue ? Model.DrawnTileId :
                            key >= 0 && key < Model.HandTileIds.Count ? Model.HandTileIds[key] : (uint?)null;
                        bool pulsing = id.HasValue && MarkPulseIds != null && MarkPulseIds.Contains(id.Value);
                        DrawHandMarkOverlay(fa, fb, fc, fd, pulsing ? MarkPulseBadgeOpacity : 1f);
                        if (pulsing && MarkPulseOpacity > 0f)
                        {
                            Outline(fa, fb, fc, fd, new Color(MarkAmber.r, MarkAmber.g, MarkAmber.b, MarkPulseOpacity), 2f);
                            LastMarkPulseCount++;
                        }
                    }
                }

                Line(Top(u), Face(u), Seam, .64f);
                Line(Face(u), Base(u), Seam, hidden ? .76f : 1.12f);
            }
            if (lifted) Outline(Top(x), Top(end), Base(end), Base(x), Gold, 2.4f);
        }

        private void Own()
        {
            int n = Model.Hand.Count;
            if (OpeningElapsed >= 0)
            {
                int visible = V3OpeningTiming.VisibleCount(0, OpeningDealer, OpeningElapsed);
                for (int slot = 0; slot < n; slot++)
                {
                    int source = OpeningSources != null && slot < OpeningSources.Length ? OpeningSources[slot] : slot;
                    if (source >= visible) continue;
                    if (!TryComputeOwnTileOutline(slot, n, Model.Drawn >= 0, -1, out Vector2 top, out _, out _, out Vector2 face, out _, out _)) continue;
                    if (!TryComputeOwnTileOutline(source, n, Model.Drawn >= 0, -1, out Vector2 sourceTop, out _, out _, out Vector2 sourceFace, out _, out _)) continue;
                    float progress = Mathf.Clamp01((OpeningElapsed - 480f) / 220f);
                    progress = progress * progress * (3f - 2f * progress);
                    float x = Mathf.Lerp(sourceFace.x, face.x, progress);
                    float y = Mathf.Lerp(sourceTop.y, top.y, progress);
                    if (Math.Abs(source - slot) >= 3) y -= 64f * Mathf.Sin(progress * Mathf.PI);
                    bool disabled = slot < Model.HandDisabled.Count && Model.HandDisabled[slot];
                    Standing(x, y - V3OpeningTiming.DealOffset(source, OpeningElapsed), 1, false, slot, disabled: disabled);
                    _lastOpeningSeatTiles[0]++;
                }
                if (Model.Drawn >= 0 && visible > n && TryComputeOwnTileOutline(n, n, true, -1, out Vector2 drawTop, out _, out _, out Vector2 drawFace, out _, out _))
                {
                    Standing(drawFace.x, drawTop.y - V3OpeningTiming.DealOffset(13, OpeningElapsed), 1, false, n,
                        overrideTile: Model.Drawn, disabled: Model.DrawnDisabled, markedOverride: Model.DrawnMarked,
                        preselectedOverride: Model.DrawnPreselected);
                    _lastOpeningSeatTiles[0]++;
                }
                return;
            }
            int sel = Model.Selected;
            bool IsSlotDisabled(int idx) => idx >= 0 && idx < Model.HandDisabled.Count && Model.HandDisabled[idx];

            int i = 0;
            while (i < n)
            {
                if (i == sel || IsHandSlotHidden(i) || (SelectionMotion != null && SelectionMotion.Lift(i, SelectionNow) > .001f))
                {
                    if (i != sel && !IsHandSlotHidden(i))
                    {
                        Span<Vector2> points = stackalloc Vector2[6];
                        if (TryGetOwnTileOutlinePoints(i, points, false))
                            Standing(points[5].x, points[0].y, 1, false, i, lifted: false, overrideTile: null, disabled: IsSlotDisabled(i));
                    }
                    i++;
                    continue;
                }

                bool disabled = IsSlotDisabled(i);
                int runStart = i;
                while (i < n && i != sel && !IsHandSlotHidden(i) &&
                    (SelectionMotion == null || SelectionMotion.Lift(i, SelectionNow) <= .001f) && IsSlotDisabled(i) == disabled)
                {
                    i++;
                }

                int runCount = i - runStart;
                if (TryComputeOwnTileOutline(runStart, n, Model.Drawn >= 0, -1, out Vector2 rTopLeft, out _, out _, out Vector2 rFaceLeft, out _, out _))
                {
                    Standing(rFaceLeft.x, rTopLeft.y, runCount, false, runStart, lifted: false, overrideTile: null, disabled: disabled);
                }
            }

            Span<Vector2> selectedPoints = stackalloc Vector2[6];
            if (sel >= 0 && sel < n && !IsHandSlotHidden(sel) && TryGetOwnTileOutlinePoints(sel, selectedPoints, false))
            {
                Standing(selectedPoints[5].x, selectedPoints[0].y, 1, false, sel, lifted: true, overrideTile: null, disabled: IsSlotDisabled(sel));
            }

            Span<Vector2> drawnPoints = stackalloc Vector2[6];
            if (Model.Drawn >= 0 && !IsHandSlotHidden(n) && TryGetOwnTileOutlinePoints(n, drawnPoints, false))
            {
                bool up = sel == n;
                Standing(
                    drawnPoints[5].x,
                    drawnPoints[0].y,
                    1,
                    false,
                    n,
                    lifted: up,
                    overrideTile: Model.Drawn,
                    disabled: Model.DrawnDisabled,
                    markedOverride: Model.DrawnMarked,
                    preselectedOverride: Model.DrawnPreselected);
            }
        }

        // Long inset seams of mahjong-table-felt-inset.png, fitted over y=157..711.
        // Convert horizontal run per vertical pixel to 1080 x 600 table coordinates.
        private static float FeltSlope(int seat) =>
            (seat == 1 ? -.204788f : .208504f) * (1080f / 1672f) * (941f / 600f);

        // Intersection of the two fitted felt seams in the 1080 x 600 frame.
        // A longitudinal edge passes through its local anchor and this point.
        private static float FeltX(float anchorX, float anchorY, float y) =>
            anchorX + (anchorX - 536.727f) * (y - anchorY) / (anchorY + 1183.814f);

        public static Vector2 SidePoint(int seat, float i, float inward, float down, bool usePerspective = false)
        {
            bool left = seat == 1;
            float u = left ? i : 13 - i;
            float run = (left ? 9.46f : 9.1f) * u / (1 - .009f * u);
            float y = ((left ? 34 : 106) + run) * 1.79f;
            const float sectionScale = 1 / (1 - .009f * 6.5f);
            var anchor = Homes[seat];
            float dx = (left ? 1 : -1) * inward * sectionScale * 1080 / 582;
            float dy = down * sectionScale * 1.79f;
            float x = usePerspective
                ? FeltX(anchor.x + dx, anchor.y + dy, y + dy)
                : anchor.x + (y - anchor.y) * FeltSlope(seat) + dx;
            return new Vector2(x, y + dy);
        }

        private void Side(int s, float first, int count, IReadOnlyList<int>? knownSlotFaces = null, int slotBase = 0)
        {
            if (count <= 0) return;
            bool left = s == 1;
            float far = left ? first : first + count, near = left ? first + count : first;
            Vector2 At(float i, float x, float y) => SidePoint(s, i, x, y, Perspective);
            Vector2 A(float i) => At(i, 0, 0);
            Vector2 B(float i) => At(i, -10.5f, 0);
            Vector2 D(float i) => At(i, -6.2f, 13.5f);
            Vector2 F(float i) => At(i, 4.3f, 13.5f);
            Vector2 Lip(float i) => At(i, -2.7f, 0);

            Quad(A(far), A(near), B(near), B(far), Color.Lerp(Edge, Color.white, .68f), Color.Lerp(Edge, Color.white, .88f));
            Quad(A(far), A(near), F(near), F(far), Back, Color.Lerp(Back, Color.black, .14f));
            Line(B(far), B(near), Seam, .7f);
            Line(F(far), F(near), Seam, .7f);
            Line(A(far), A(near), Edge, .6f);

            for (int j = 0; j < count; j++)
            {
                float i = left ? far + j : far - j;
                float iNext = left ? i + 1f : i - 1f;
                int key = slotBase + j;
                int knownFace = (knownSlotFaces != null && key >= 0 && key < knownSlotFaces.Count)
                    ? knownSlotFaces[key]
                    : -1;
                if (knownFace >= 0 && TryComputeSideTileFaceQuad(s, i, Perspective, out Vector2 qa, out Vector2 qb, out Vector2 qc, out Vector2 qd))
                {
                    Vector2 qCenter = (qa + qb + qc + qd) * 0.25f;
                    const float inset = 0.96f;
                    Vector2 ia = Vector2.Lerp(qCenter, qa, inset);
                    Vector2 ib = Vector2.Lerp(qCenter, qb, inset);
                    Vector2 ic = Vector2.Lerp(qCenter, qc, inset);
                    Vector2 id = Vector2.Lerp(qCenter, qd, inset);
                    Color baseVeil = Color.Lerp(Paper, Color.white, 0.35f);
                    Color veilTop = new Color(baseVeil.r, baseVeil.g, baseVeil.b, 0.74f);
                    Color veilBot = new Color(baseVeil.r * 0.92f, baseVeil.g * 0.92f, baseVeil.b * 0.92f, 0.74f);
                    Quad(ia, ib, ic, id, veilTop, veilBot);
                    Glyph(ia, ib, ic, id, knownFace, side: false, tint: new Color(1f, 1f, 1f, 0.92f));
                    Outline(ia, ib, ic, id, new Color(MarkAmber.r, MarkAmber.g, MarkAmber.b, 0.82f), 1.15f);
                }
                else
                {
                    Quad(A(i), A(iNext), Lip(iNext), Lip(i), Back);
                    Motif(At(i + (left ? .5f : -.5f), 2.15f, 6.75f),
                        (A(i + (left ? 1 : -1)) - A(i)) * .19f, (F(i) - A(i)) * .165f);
                }
            }

            for (int j = 0; j <= count; j++)
            {
                float i = left ? far + j : far - j;
                Line(B(i), A(i), Seam, .62f);
                Line(A(i), F(i), Seam, .72f);
            }

            // Continue the back strip over the exposed end of the standing stack.
            var lipBase = At(near, 4.3f - 2.7f, 13.5f);
            Quad(Lip(near), B(near), D(near), lipBase, Color.Lerp(Edge, Color.white, .65f), Edge);
            Quad(A(near), Lip(near), lipBase, F(near), Back, Color.Lerp(Back, Color.black, .23f));
            Outline(A(near), B(near), D(near), F(near), Seam);
        }

        private void Opponent(int s, V3PublicSeat seat)
        {
            if (seat.Count <= 0) return;
            if (OpeningElapsed >= 0)
            {
                int visible = V3OpeningTiming.VisibleCount(s, OpeningDealer, OpeningElapsed);
                int main = Math.Min(13, visible);
                bool extra = visible > 13;
                _lastOpeningSeatTiles[s] = main + (extra ? 1 : 0);
                if (s == 2)
                {
                    float x = 755 - 26.6f * 13;
                    Standing(x, 14, main, true);
                    if (extra) Standing(x - 38.6f, 14, 1, true);
                }
                else
                {
                    if (s == 3 && extra) Side(s, 13.55f, 1);
                    Side(s, 0, main);
                    if (s == 1 && extra) Side(s, 13.55f, 1);
                }
                return;
            }
            bool hasDraw = seat.SplitDraw && seat.Count > 0;
            int n = Math.Max(0, seat.Count - (hasDraw ? 1 : 0));
            IReadOnlyList<int>? knownSlots = seat.KnownHandSlotFaces.Count > 0 ? seat.KnownHandSlotFaces : null;
            if (s == 2)
            {
                float x = 755 - 26.6f * n;
                Standing(x, 14, n, true, slot: 0, knownSlotFaces: knownSlots);
                if (hasDraw && PublicDraw?.ScreenSeat != s) Standing(x - 38.6f, 14, 1, true, slot: n, knownSlotFaces: knownSlots);
                return;
            }
            if (s == 3 && hasDraw && PublicDraw?.ScreenSeat != s) Side(s, n + .55f, 1, knownSlots, slotBase: n);
            Side(s, 0, n, knownSlots, slotBase: 0);
            if (s == 1 && hasDraw && PublicDraw?.ScreenSeat != s) Side(s, n + .55f, 1, knownSlots, slotBase: n);
        }

        private void OpeningWall()
        {
            if (OpeningElapsed < 0 || OpeningElapsed >= 180) return;
            float approach = Mathf.Clamp01(OpeningElapsed / 180f);
            float alpha = OpeningElapsed <= 102 ? 1f : 1f - (OpeningElapsed - 102f) / 78f;
            Color back = Back; back.a *= alpha;
            Color rim = Edge; rim.a *= alpha;
            for (int s = 0; s < 4; s++)
            {
                bool side = s == 1 || s == 3;
                float outward = side ? 201f + 36f * (1f - approach) : 111f + 12f * (1f - approach);
                for (int j = -8; j <= 8; j++)
                {
                    float pitch = side ? 13.5f : 20f;
                    Vector2 pos = new Vector2(540, 267) + Rotate(s, j * pitch, outward);
                    Vector2 u = Rotate(s, pitch * .46f, 0), v = Rotate(s, 0, side ? 10f : 13f);
                    Quad(pos - u - v, pos + u - v, pos + u + v, pos - u + v, back);
                    Outline(pos - u - v, pos + u - v, pos + u + v, pos - u + v, rim);
                    LastOpeningWallBacks++;
                }
            }
        }

        private static Vector2 Rotate(int s, float u, float v)
        {
            switch (s)
            {
                case 1: return new Vector2(-v, u);
                case 2: return new Vector2(-u, -v);
                case 3: return new Vector2(v, -u);
                default: return new Vector2(u, v);
            }
        }

        private const float SideRiverStart = 77, SideRiverGap = 11, HalfRow = 54;

        private static void RiverRowLayout(int seat, int row, out int visualRow, out float offset)
        {
            visualRow = seat == 0 && row >= 5 ? (row - 5) % 4 : row;
            offset = seat == 0 && row >= 5 ? 124f + ((row - 5) / 4) * 116f : 0f;
        }

        private static float RiverRunOffset(float offset, int first, int start, int marker)
        {
            return offset + start * 18f + (marker - 1 >= first && marker - 1 < first + start ? 8f : 0f);
        }

        private static void RiverPileOrigin(int seat, int row, float offset, out float u, out float y)
        {
            bool side = seat == 1 || seat == 3;
            u = -HalfRow + offset;
            y = (side ? SideRiverStart : seat == 2 ? 69 : 55) + (row + 1) * 26f;
        }

        private static Vector2 SideRiverPoint(int seat, float along, float outward, float z, bool usePerspective)
        {
            // Map the ends of a normal six-tile row to the corners of the compass.
            // Extra length from a turned tile extends only beyond the far end.
            float t = along / HalfRow;
            const float taper = .00055f * HalfRow;
            float y = CompassHalfHeight * (t - taper) / (1 - taper * t);
            float gap = SideRiverGap + (outward - SideRiverStart) * 1.68f;
            float depth = z * 1.92f;
            float inset = (CompassHalfWidth + gap) * depth / 950;
            float sign = seat == 1 ? -1 : 1;
            float x = usePerspective
                ? FeltX(540 + sign * (CompassHalfWidth + gap - inset), CompassY + depth, CompassY + y + depth)
                : 540 + RimOffset(seat, y) + sign * (gap - inset);
            return new Vector2(x, CompassY + y + depth);
        }

        public static Vector2 Project(int s, float u, float v, float z, bool river, bool usePerspective = false)
        {
            Vector2 p = Rotate(s, u, v);
            if (river)
            {
                // Reserve four rows from the start. Perspective depends only on table position.
                if (s == 1 || s == 3) return SideRiverPoint(s, p.y, v, z, usePerspective);
                float perspective = 1 / (1 - .00055f * p.y);
                float depth = z * 1.92f * perspective;
                return new Vector2(540 + 1.68f * p.x * perspective * (1 - depth / 950), 265 + 1.115f * p.y * perspective + depth);
            }
            var pos = Anchors[s];
            float scale = .8f * (1 + pos.y / 1800), horizon = 1170 + pos.y;
            float dy = p.y * scale * .642f * horizon / 1200, k = 1 / (1 - dy / horizon), drop = z * k * scale;
            float px = 540 + (pos.x - 540 + p.x * scale) * k;
            return new Vector2(px + (540 - px) * drop / 1850, pos.y + dy * k + drop);
        }

        private readonly List<(Vector2 point, bool back)> contour = new List<(Vector2, bool)>(24);
        private readonly List<Vector2> baseline = new List<Vector2>(12);
        private readonly List<(float x, float y, float w, float h, int tile, bool rotated, bool marked, uint? id)> panels =
            new List<(float, float, float, float, int, bool, bool, uint?)>(10);

        // One stepped contour for a complete row. Internal edges never get a side wall.
        private void Pile(
            int seat,
            IList<int> tiles,
            int first,
            int count,
            int turn,
            bool add,
            float right,
            int row = -1,
            int addedTile = -1,
            float uOffset = 0f,
            IList<bool>? markedFlags = null,
            bool addedMarked = false,
            bool hideAdded = false,
            IList<uint?>? tileIds = null,
            uint? addedTileId = null,
            int evidenceGroup = -1)
        {
            if (count <= 0) return;
            bool river = row >= 0;
            float w = river ? 18 : 34, h = river ? 26 : 44;
            float thickness = river ? 2.6f * Skin.riverDepth / 100f : 6.5f * Skin.meldDepth / 100f;
            bool sideRiver = river && (seat == 1 || seat == 3);
            float y = river ? ((sideRiver ? SideRiverStart : seat == 2 ? 69 : 55) + (row + 1) * h) : 0;
            float u = river ? (-HalfRow + uOffset) : right - count * w - (turn < 0 ? 0 : h - w);
            if (river) RiverPileOrigin(seat, row, uOffset, out u, out y);
            Vector2 P(Vector2 p, float z = 0) => Project(seat, p.x, p.y, z, river, Perspective);
            contour.Clear();
            baseline.Clear();
            panels.Clear();
            bool hasStackedAdded = false;
            float stackedX = 0f, stackedY = 0f, stackedW = 0f, stackedH = 0f;
            int stackedTile = -1;
            for (int i = 0; i < count; i++)
            {
                bool turned = i == turn, extra = turned && add && !river;
                float width = turned ? h : w, depth = turned ? w : h;
                // Side riichi tiles keep their inner edge on the same line as upright tiles.
                float end = sideRiver ? y - h + depth : y;
                float far = end - depth;
                int tileIdx = first + i;
                bool back = tiles[tileIdx] < 0;
                bool tileMarked = !back && markedFlags != null && tileIdx >= 0 && tileIdx < markedFlags.Count && markedFlags[tileIdx];
                // Base contour covers the ground layer (z = 0..thickness).
                if (i == 0 || contour[contour.Count - 1].point.y != far)
                    contour.Add((new Vector2(u, far), i == 0 || far < contour[contour.Count - 1].point.y ? back : tiles[first + i - 1] < 0));
                contour.Add((new Vector2(u + width, far), back));
                baseline.Add(new Vector2(u, end));
                uint? tileId = tileIds != null && tileIdx >= 0 && tileIdx < tileIds.Count ? tileIds[tileIdx] : null;
                panels.Add((u, end - depth, width, depth, tiles[tileIdx], turned, tileMarked, tileId));
                if (extra && !hideAdded)
                {
                    // AddedKan fourth tile sits as a distinct upper layer (z < 0 -> above the called tile),
                    // shifted inward by ~85% depth so both tile faces and vertical separation remain clearly visible.
                    hasStackedAdded = true;
                    stackedX = u;
                    stackedY = end - depth * 1.85f;
                    stackedW = width;
                    stackedH = depth;
                    stackedTile = addedTile;
                }
                u += width;
            }
            contour.Add((new Vector2(u, baseline[count - 1].y), tiles[first + count - 1] < 0));
            for (int i = count - 1; i >= 0; i--)
            {
                var edge = baseline[i];
                contour.Add((edge, tiles[first + i] < 0));
                if (i == 0 || edge.y == baseline[i - 1].y) continue;
                var step = new Vector2(edge.x, baseline[i - 1].y);
                contour.Add((step, tiles[first + (step.y > edge.y ? i - 1 : i)] < 0));
            }
            for (int i = 0; i < contour.Count; i++)
            {
                var p = contour[i].point;
                var (q, inverted) = contour[(i + 1) % contour.Count];
                var a = P(p);
                var b = P(q);
                var c = P(q, thickness);
                var d = P(p, thickness);
                if (!V3MotionContour.Visible(new V3MotionPoint(a.x, a.y), new V3MotionPoint(b.x, b.y), new V3MotionPoint(d.x, d.y), true)) continue;
                DrawPileEdge(a, b, c, d, inverted);
                var next = P(contour[(i + 2) % contour.Count].point);
                if ((next.x - b.x) * (c.y - b.y) - (next.y - b.y) * (c.x - b.x) >= 0) Line(b, c, Seam, .48f);
            }
            for (int panelIndex = 0; panelIndex < panels.Count; panelIndex++)
            {
                var t = panels[panelIndex];
                var a = P(new Vector2(t.x, t.y));
                var b = P(new Vector2(t.x + t.w, t.y));
                var c = P(new Vector2(t.x + t.w, t.y + t.h));
                var d = P(new Vector2(t.x, t.y + t.h));
                bool shiny = t.tile >= 0 && IsShinyTile(t.tile);
                Color fill = t.tile < 0 ? Back : (shiny ? Color.Lerp(Paper, new Color(0.82f, 0.86f, 0.92f, 1f), 0.36f) : Paper);
                Quad(a, b, c, d, fill, Color.Lerp(fill, Color.black, .05f));
                Glyph(a, b, c, d, t.tile, t.rotated);
                if (shiny) SweepQuad(a, b, c, d, rotated: t.rotated);
                bool pulsing = t.id.HasValue && MarkPulseIds != null && MarkPulseIds.Contains(t.id.Value);
                if (t.marked) DrawRounds(t.id,a,b,c,d,pulsing ? MarkPulseBadgeOpacity : 1f);
                if (t.marked && t.id.HasValue && MarkPulseIds != null && MarkPulseIds.Contains(t.id.Value) && MarkPulseOpacity > 0f)
                { Outline(a, b, c, d, new Color(MarkAmber.r, MarkAmber.g, MarkAmber.b, MarkPulseOpacity), 2f); LastMarkPulseCount++; }
                Outline(a, b, c, d, Seam, .65f);
                if ((river || evidenceGroup >= 0) && PublicTileDrawn != null)
                {
                    Vector2 Map(Vector2 point) => MapPoint(seat + (river ? 4 : 8), point, Skin);
                    V3MotionPoint Point(Vector2 point) { var mapped = Map(point); return new V3MotionPoint(mapped.x, mapped.y); }
                    var pose = new V3MotionPose(Point(a), Point(b), Point(c), Point(d));
                    PublicTileDrawn(new V3PublicTileDraw(PublicDrawRevision, false, 0, 0, seat, river ? -1 : evidenceGroup, river ? first + panelIndex : panelIndex,
                        t.tile < 0 ? null : t.id, t.tile < 0, t.rotated, pose));
                }
                if (hasStackedAdded && t.rotated)
                {
                    DrawStackedAddedKanTile(seat, stackedX, stackedY, stackedW, stackedH, thickness, stackedTile, addedMarked, addedTileId);
                    if (seat > 0 && evidenceGroup >= 0 && PublicTileDrawn != null && TryAddedKanFace(seat, evidenceGroup, out V3MotionPose addedPose))
                        PublicTileDrawn(new V3PublicTileDraw(PublicDrawRevision, false, 0, 0, seat, evidenceGroup, count,
                            addedTileId, false, true, addedPose));
                    hasStackedAdded = false;
                }
            }
        }

        private void DrawPileEdge(Vector2 a, Vector2 b, Vector2 c, Vector2 d, bool inverted, float detailScale = 1f)
        {
                // Vertical flanks are shaded more than the edge facing the viewer.
                bool flank = Mathf.Abs(b.y - a.y) > Mathf.Abs(b.x - a.x);
                var high = Color.Lerp(Edge, Color.white, flank ? .35f : .74f);
                var low = flank ? Color.Lerp(Edge, Seam, .32f) : Color.Lerp(Edge, Color.white, .27f);
                var rim = Color.Lerp(Back, Color.black, flank ? .29f : .09f);
                float join = inverted ? .24f : .76f;
                var l = Vector2.Lerp(a, d, join);
                var r = Vector2.Lerp(b, c, join);
                var shade = (d - a).normalized * (2 * detailScale);
                Quad(d, c, c + shade, d + shade, Shadow, Color.clear);
                Quad(a, b, r, l, inverted ? Back : high, inverted ? rim : low);
                Quad(l, r, c, d, inverted ? high : rim, inverted ? low : Color.Lerp(rim, Color.black, .27f));
                Line(c, d, Seam, .55f * detailScale);
                Line(a, d, Seam, .48f * detailScale);
        }

        private void DrawStandingShadow(Vector2 a, Vector2 b, Vector2 c, Vector2 d, float opacity)
        {
            Quad(a, b, c, d, new Color(Shadow.r, Shadow.g, Shadow.b, Shadow.a * opacity));
        }

        // Use the same compact numeral for the river, melds, indicators and wall.
        internal static void RoundDigit(float left,float bottom,float width,int rounds,float alpha,
            System.Action<float,float,float,float,Color> box)
        {
            float k = Mathf.Clamp(width*.055f,1.1f,2.4f);
            float top = bottom-7*k;
            box(left,top,5*k,7*k,new Color(1f,.77f,.21f,.98f*alpha));
            int bits=rounds==0?0x3f:rounds==1?6:rounds==2?0x5b:0x4f;
            void Bar(int bit,float x,float y,float w,float h)
            {
                if((bits & bit)!=0) box(left+x*k,top+y*k,w*k,h*k,new Color(.12f,.055f,.01f,alpha));
            }
            Bar(1,1,1,3,.8f);Bar(2,3.2f,1,.8f,2.6f);Bar(4,3.2f,3.4f,.8f,2.6f);
            Bar(8,1,5.2f,3,.8f);Bar(16,1,3.4f,.8f,2.6f);Bar(32,1,1,.8f,2.6f);Bar(64,1,3.1f,3,.8f);
        }

        private void DrawRounds(uint? id,Vector2 a,Vector2 b,Vector2 c,Vector2 d,float opacity)
        {
            if(!id.HasValue || !Model.MarkRounds.TryGetValue(id.Value,out int rounds))return;
            float left=Mathf.Min(Mathf.Min(a.x,b.x),Mathf.Min(c.x,d.x));
            float right=Mathf.Max(Mathf.Max(a.x,b.x),Mathf.Max(c.x,d.x));
            float bottom=Mathf.Max(Mathf.Max(a.y,b.y),Mathf.Max(c.y,d.y));
            RoundDigit(left,bottom,right-left,rounds,opacity,(x,y,w,h,color)=>
                Quad(new Vector2(x,y),new Vector2(x+w,y),new Vector2(x+w,y+h),new Vector2(x,y+h),color));
        }

        private void DrawHandMarkOverlay(Vector2 a, Vector2 b, Vector2 c, Vector2 d, float opacity, float detailScale = 1f)
        {
            Vector2 left = Vector2.Lerp(a, b, .66f);
            Vector2 bottom = Vector2.Lerp(b, c, .15f);
            Vector2 bottomLeft = Vector2.Lerp(left, Vector2.Lerp(d, c, .66f), .15f);
            Quad(left, b, bottom, bottomLeft, new Color(MarkAmber.r, MarkAmber.g, MarkAmber.b, .88f * opacity));
        }

        private void DrawTileMarkOverlay(Vector2 a, Vector2 b, Vector2 c, Vector2 d, float opacity = 1f, float detailScale = 1f)
        {
            DrawHandMarkOverlay(a, b, c, d, opacity, detailScale);
        }

        private void DrawStackedAddedKanTile(int seat, float x, float y, float w, float h, float thickness, int tile, bool marked = false, uint? tileId = null)
        {
            // Upper layer sits cleanly above the ground layer (zTop < 0 == closer to camera / stacked tier),
            // with its bottom edge resting on the z = 0 plane of the called tile below.
            float zTop = -thickness * 0.55f;
            float zBot = 0f;
            Vector2 P(float px, float py, float z) => Project(seat, px, py, z, false, Perspective);

            Vector2[] corners =
            {
                new Vector2(x, y),
                new Vector2(x + w, y),
                new Vector2(x + w, y + h),
                new Vector2(x, y + h)
            };

            for (int i = 0; i < 4; i++)
            {
                Vector2 p = corners[i];
                Vector2 q = corners[(i + 1) % 4];
                Vector2 a = P(p.x, p.y, zTop);
                Vector2 b = P(q.x, q.y, zTop);
                Vector2 c = P(q.x, q.y, zBot);
                Vector2 d = P(p.x, p.y, zBot);
                if ((b.x - a.x) * (d.y - a.y) - (b.y - a.y) * (d.x - a.x) >= 0) continue;

                bool flank = Mathf.Abs(b.y - a.y) > Mathf.Abs(b.x - a.x);
                Color high = Color.Lerp(Edge, Color.white, flank ? .35f : .74f);
                Color low = flank ? Color.Lerp(Edge, Seam, .32f) : Color.Lerp(Edge, Color.white, .27f);
                Color rim = Color.Lerp(Back, Color.black, flank ? .29f : .09f);
                Vector2 l = Vector2.Lerp(a, d, .76f);
                Vector2 r = Vector2.Lerp(b, c, .76f);
                Vector2 shade = (d - a).normalized * 2f;
                Quad(d, c, c + shade, d + shade, Shadow, Color.clear);
                Quad(a, b, r, l, high, low);
                Quad(l, r, c, d, rim, Color.Lerp(rim, Color.black, .27f));
                Line(c, d, Seam, .55f);
                Line(a, d, Seam, .48f);
            }

            Vector2 ta = P(x, y, zTop);
            Vector2 tb = P(x + w, y, zTop);
            Vector2 tc = P(x + w, y + h, zTop);
            Vector2 td = P(x, y + h, zTop);
            bool shiny = tile >= 0 && IsShinyTile(tile);
            Color fill = tile < 0 ? Back : (shiny ? Color.Lerp(Paper, new Color(0.82f, 0.86f, 0.92f, 1f), 0.36f) : Paper);
            Quad(ta, tb, tc, td, fill, Color.Lerp(fill, Color.black, .05f));
            Glyph(ta, tb, tc, td, tile, true);
            if (shiny)
            {
                SweepQuad(ta, tb, tc, td, rotated: true);
            }
            if (marked && tile >= 0)
            {
                bool pulsing = tileId.HasValue && MarkPulseIds != null && MarkPulseIds.Contains(tileId.Value);
                DrawRounds(tileId,ta,tb,tc,td,pulsing ? MarkPulseBadgeOpacity : 1f);
                if (tileId.HasValue && MarkPulseIds != null && MarkPulseIds.Contains(tileId.Value) && MarkPulseOpacity > 0f)
                { Outline(ta, tb, tc, td, new Color(MarkAmber.r, MarkAmber.g, MarkAmber.b, MarkPulseOpacity), 2f); LastMarkPulseCount++; }
            }
            Outline(ta, tb, tc, td, Seam, .65f);
        }

        private void River(int s, V3PublicSeat seat)
        {
            int count = seat.River.Count;
            if (count <= 0) return;
            // Strictly wrap at 6 tiles per row with no tile shrinking or row merging on overflow.
            // Bottom seat rows 0..4 (up to 30 discards) sit cleanly above lifted own hand (494.64 < 495.15);
            // synthetic overflow rows (r >= 5, 31+ discards) continue at 6 tiles/row in an unshrunk right-side lane.
            int rows = (count + 5) / 6;
            for (int j = 0; j < rows; j++)
            {
                // The nearer row covers the shared wall of the preceding one.
                int r = s == 0 ? j : rows - 1 - j;
                int first = r * 6;
                int rowCount = Math.Min(6, count - first);
                RiverRowLayout(s, r, out int visualRow, out float uOffset);
                int local = 0;
                while (local < rowCount)
                {
                    if (IsRiverSlotHidden(s, first + local)) { LastHiddenRiverSlotCount++; local++; continue; }
                    int start = local;
                    while (local < rowCount && !IsRiverSlotHidden(s, first + local)) local++;
                    float runOffset = RiverRunOffset(uOffset, first, start, seat.Marker);
                    Pile(s, seat.River, first + start, local - start, seat.Marker - first - start - 1,
                        false, 0, visualRow, -1, runOffset, seat.RiverMarked, tileIds: seat.RiverTileIds);
                }
            }
        }

        private bool IsRiverSlotHidden(int seat, int index)
        {
            if (TakingDiscard(seat,index)) return true;
            if (PendingCalls != null) foreach (var pending in PendingCalls)
                if (pending.Discard && pending.Seat == seat && pending.Slot == index) return true;
            if (Motions == null) return false;
            foreach (V3MotionTrack track in Motions.Tracks)
                if (track.Plan.Kind == V3MotionKind.Discard && track.Plan.ScreenSeat == seat && track.Plan.RiverIndex == index) return true;
            return false;
        }

        internal int WallDragSlot = -1;

        private bool IsHandSlotHidden(int index)
        {
            if (index == WallDragSlot) return true;
            if (PendingCalls != null) foreach (var pending in PendingCalls)
                if (pending.OwnDraw && pending.Slot == index) return true;
            if (Motions == null) return false;
            foreach (V3MotionTrack track in Motions.Tracks)
                if ((track.Plan.Kind == V3MotionKind.HandReorder || track.Plan.Kind == V3MotionKind.Draw || track.Plan.Kind == V3MotionKind.RinshanDraw || track.Plan.Kind == V3MotionKind.BeamIn || track.Plan.Kind == V3MotionKind.SleeveDraw || track.Plan.Kind == V3MotionKind.SleeveRinshan) && track.Plan.RiverIndex == index) return true;
            return false;
        }

        private void Melds(int s, V3PublicSeat seat)
        {
            if (seat.Groups.Count == 0) return;
            if (s == 1)
            {
                // For Left seat, groups grow upward (farther from viewer). Draw back-to-front.
                var rights = new float[seat.Groups.Count];
                float right = 0;
                for (int i = 0; i < seat.Groups.Count; i++)
                {
                    rights[i] = right;
                    if (seat.Groups[i].Values.Length > 0)
                    {
                        right -= seat.Groups[i].Width + 27;
                    }
                }
                for (int i = seat.Groups.Count - 1; i >= 0; i--)
                {
                    var m = seat.Groups[i];
                    if (m.Values.Length == 0) continue;
                    if (IsMeldGroupHidden(s, i)) { LastHiddenMeldGroupCount++; continue; }
                    Pile(s, m.Values, 0, m.Values.Length, m.Called, m.Added, rights[i], -1, m.Added ? m.AddedValue : -1, 0f, m.Marked, m.AddedMarked, IsAddedTileHidden(s, i), m.TileIds, m.AddedTileId, i);
                }
                return;
            }

            float curRight = 0;
            for (int i = 0; i < seat.Groups.Count; i++)
            {
                var m = seat.Groups[i];
                if (m.Values.Length == 0) continue;
                if (!IsMeldGroupHidden(s, i))
                {
                    Pile(s, m.Values, 0, m.Values.Length, m.Called, m.Added, curRight, -1, m.Added ? m.AddedValue : -1, 0f, m.Marked, m.AddedMarked, IsAddedTileHidden(s, i), m.TileIds, m.AddedTileId, i);
                }
                else LastHiddenMeldGroupCount++;
                curRight -= m.Width + (s % 2 == 1 ? 27 : 10);
            }
        }

        private bool IsMeldGroupHidden(int seat, int groupIndex)
        {
            if (PendingMelds != null && PendingMelds.Contains((seat, groupIndex))) return true;
            if (Motions == null) return false;
            foreach (V3MotionTrack track in Motions.Tracks)
                if (track.Plan.ScreenSeat == seat && track.Plan.MeldGroup == groupIndex &&
                    track.Plan.MeldSlot < Model.Public[seat].Groups[groupIndex].Values.Length) return true;
            return false;
        }

        private bool IsAddedTileHidden(int seat, int groupIndex)
        {
            if (PendingCalls != null) foreach (var pending in PendingCalls)
                if (pending.AddedKan && pending.Seat == seat && pending.Group == groupIndex) return true;
            if (Motions == null) return false;
            foreach (V3MotionTrack track in Motions.Tracks)
                if (track.Plan.ScreenSeat == seat && track.Plan.MeldGroup == groupIndex &&
                    track.Plan.MeldSlot == Model.Public[seat].Groups[groupIndex].Values.Length) return true;
            return false;
        }

        private void DoraSlots()
        {
            if (!Model.HasBoardData) return;

            float rackX = DoraRackTableRect.x;
            if (Showdown?.Hands[1] != null)
                rackX+=19f*Mathf.SmoothStep(0,1,Mathf.Clamp01((_showTime-Showdown.Starts[1])/.42f));
            float rackY = DoraRackTableRect.y;
            float rackW = DoraRackTableRect.width;
            float rackH = DoraRackTableRect.height;
            const int maxSlots = V3DoraRules.MaxDoraIndicators;
            const float tileW = 24f;
            const float tileH = 31f;
            const float gap = 3.5f;
            const float padX = 6f;
            const float padY = 2.5f;
            const float thickness = 2.6f;

            // Subtle felt pocket backing so 5 slots read as an anchored indicator rack without obstructing gameplay.
            Box(rackX + 1f, rackY + 2f, rackW, rackH, new Color(0.02f, 0.06f, 0.11f, 0.42f));
            Box(rackX, rackY, rackW, rackH, new Color(0.05f, 0.16f, 0.22f, 0.54f), new Color(0.03f, 0.11f, 0.16f, 0.54f));
            Outline(
                new Vector2(rackX, rackY),
                new Vector2(rackX + rackW, rackY),
                new Vector2(rackX + rackW, rackY + rackH),
                new Vector2(rackX, rackY + rackH),
                new Color(0.32f, 0.56f, 0.62f, 0.42f),
                0.75f);

            Color revealedRim = Color.Lerp(Edge, Color.white, .25f);
            Color hiddenRim = Color.Lerp(Back, Color.black, .22f);

            for (int i = 0; i < maxSlots; i++)
            {
                int tile = i < Model.DoraIndicators.Count ? Model.DoraIndicators[i] : -1;
                float tx = rackX + padX + i * (tileW + gap);
                float ty = rackY + padY;
                float currentWidth = tileW;
                if (DoraFlipIndex >= 0 && i > DoraFlipIndex) tile = -1;
                else if (i == DoraFlipIndex)
                {
                    float progress = Mathf.Clamp01((DoraFlipNow - DoraFlipStart) / 160f);
                    currentWidth = tileW * Mathf.Abs(1f - 2f * progress);
                    tx += (tileW - currentWidth) * .5f;
                    if (progress < .5f) tile = -1;
                }
                if (!DoraFaceVisible(i)) tile = -1;
                if (OpeningElapsed >= 0 && i == 0) LastOpeningIndicatorFaceVisible = tile >= 0;
                var a = new Vector2(tx, ty);
                var b = new Vector2(tx + currentWidth, ty);
                var c = new Vector2(tx + currentWidth, ty + tileH);
                var d = new Vector2(tx, ty + tileH);
                var dc = c + new Vector2(0f, thickness);
                var dd = d + new Vector2(0f, thickness);
                var sc = dc + new Vector2(0f, 1.8f);
                var sd = dd + new Vector2(0f, 1.8f);

                Quad(dd, dc, sc, sd, Shadow, Color.clear);
                Color rimColor = tile < 0 ? hiddenRim : revealedRim;
                Quad(d, c, dc, dd, rimColor, Color.Lerp(rimColor, Color.black, .22f));
                Color fill = tile < 0 ? Back : Paper;
                Quad(a, b, c, d, fill, Color.Lerp(fill, Color.black, .05f));
                // Indicator tiles must NEVER receive dora-sweep treatment themselves.
                Glyph(a, b, c, d, tile);
                if (tile >= 0 && i < Model.DoraIndicatorsMarked.Count && Model.DoraIndicatorsMarked[i])
                {
                    bool pulsing = i < Model.DoraIndicatorIds.Count && MarkPulseIds != null && MarkPulseIds.Contains(Model.DoraIndicatorIds[i]);
                    if (i < Model.DoraIndicatorIds.Count) DrawRounds(Model.DoraIndicatorIds[i],a,b,c,d,pulsing ? MarkPulseBadgeOpacity : 1f);
                    if (i < Model.DoraIndicatorIds.Count && MarkPulseIds != null && MarkPulseIds.Contains(Model.DoraIndicatorIds[i]) && MarkPulseOpacity > 0f)
                    { Outline(a, b, c, d, new Color(MarkAmber.r, MarkAmber.g, MarkAmber.b, MarkPulseOpacity), 2f); LastMarkPulseCount++; }
                }
                Outline(a, b, c, d, Seam, .65f);
                LastDoraSlotCount++;
            }
        }

        protected override void OnPopulateMesh(VertexHelper vh)
        {
            if (MotionLayer) _renderedDiscards.Clear();
            if (PublicTileDrawn != null) PublicDrawRevision++;
            Array.Clear(_lastOpeningSeatTiles, 0, _lastOpeningSeatTiles.Length);
            LastOpeningWallBacks = 0;
            LastOpeningIndicatorFaceVisible = false;
            vh.Clear();
            mesh = vh;
            screen = rectTransform.rect;
            group = -1;
            _motionVertexOffset = Vector2.zero;
            _lineFeatherScale = 1f;
            LastSweepQuadCount = 0;
            LastDoraSlotCount = 0;
            LastMotionTileCount = 0;
            LastMarkPulseCount = 0;
            LastHiddenMeldGroupCount = 0;
            LastHiddenRiverSlotCount = 0;
            EnsureCanvasShaderChannels();
            if (sheet == null) return;
            if (MotionLayer)
            {
                if (PendingCalls != null) foreach (var pending in PendingCalls)
                {
                    if (pending.OwnDraw) continue;
                    for (int i = 0; i < pending.Starts.Length; i++)
                    {
                        V3MotionPose p = pending.Starts[i];
                        Vector2 a = new Vector2(p.A.X, p.A.Y), b = new Vector2(p.B.X, p.B.Y);
                        Vector2 c = new Vector2(p.C.X, p.C.Y), d = new Vector2(p.D.X, p.D.Y);
                        int face = pending.Anonymous ? -1 : pending.Faces[i];
                        Color fill = face < 0 ? Back : Paper;
                        Quad(a, b, c, d, fill, Color.Lerp(fill, Color.black, .08f));
                        if (face >= 0) Glyph(a, b, c, d, face);
                        bool marked = pending.OwnCall ? i < pending.Marks.Length && pending.Marks[i] : (pending.Discard || pending.AddedKan || i == pending.Slot) && pending.Marked;
                        if (face >= 0 && marked) DrawTileMarkOverlay(a, b, c, d, 1f, Skin.scales[pending.Seat + 8]);
                        Outline(a, b, c, d, Seam, .8f);
                        LastMotionTileCount++;
                        if ((pending.Group >= 0 || pending.Discard) && PublicTileDrawn != null)
                            PublicTileDrawn(new V3PublicTileDraw(PublicDrawRevision, true, pending.Sequence, pending.Ordinal, pending.Seat,
                                pending.Group, pending.AddedKan ? pending.Slot : i,
                                pending.Anonymous ? null : i < pending.Tiles.Length ? pending.Tiles[i] : null,
                                pending.Anonymous, pending.AddedKan || i == pending.Slot, p));
                    }
                }
                // Hand rearrangement can cross the tiles leaving that hand for
                // a meld. Draw the departing call tiles last so the three or
                // four confirmed entities remain visible over the closing hand.
                if (Motions != null) for (int pass = 0; pass < 2; pass++) foreach (V3MotionTrack track in Motions.Tracks)
                {
                    if (!track.HasStarted(MotionNow)) continue;
                    bool handReorder = track.Plan.Kind == V3MotionKind.HandReorder || track.Plan.Kind == V3MotionKind.Draw || track.Plan.Kind == V3MotionKind.RinshanDraw || track.Plan.Kind == V3MotionKind.BeamIn || track.Plan.Kind == V3MotionKind.BeamOut || track.Plan.Kind == V3MotionKind.SleeveDraw || track.Plan.Kind == V3MotionKind.SleeveRinshan;
                    if ((pass == 0) != handReorder) continue;
                    var handoffKey = (track.Plan.TileId, track.Plan.EventSeq, track.Plan.EventOrdinal);
                    bool firstHandoff = false;
                    if (_handoffFirstFrames.TryGetValue(handoffKey, out int firstFrame))
                    {
                        if (firstFrame < 0) { firstFrame = Time.frameCount; _handoffFirstFrames[handoffKey] = firstFrame; }
                        firstHandoff = firstFrame == Time.frameCount;
                        if (!firstHandoff) _handoffFirstFrames.Remove(handoffKey);
                    }
                    V3MotionSample sample = track.Sample(firstHandoff ? track.StartedMilliseconds : MotionNow);
                    if (!sample.DynamicOwnsTile) continue;
                    LastMotionTileCount++;
                    var pose = sample.Pose;
                    if (track.Plan.Kind == V3MotionKind.Discard)
                        _renderedDiscards[track.Plan.TileId] = (track.Plan.ScreenSeat, track.Plan.EventSeq, track.Plan.EventOrdinal, pose);
                    Vector2 a = new Vector2(pose.A.X, pose.A.Y), b = new Vector2(pose.B.X, pose.B.Y);
                    Vector2 c = new Vector2(pose.C.X, pose.C.Y), d = new Vector2(pose.D.X, pose.D.Y);
                    Vector2 ta = new Vector2(pose.TopA.X, pose.TopA.Y), tb = new Vector2(pose.TopB.X, pose.TopB.Y);
                    Vector2 bc = new Vector2(pose.BottomC.X, pose.BottomC.Y), bd = new Vector2(pose.BottomD.X, pose.BottomD.Y);
                    Vector2 ma = Vector2.Lerp(ta, a, .4f), mb = Vector2.Lerp(tb, b, .4f);
                    float standing = handReorder ? 1f : 1f - sample.Progress;
                    Color startSeam = new Color(Seam.r, Seam.g, Seam.b, Seam.a * standing);
                    Color cap = Color.Lerp(Edge, Color.white, .86f);
                    float disabledWeight = track.Plan.StartDisabled ? standing : 0f;
                    Color surface = Color.Lerp(Paper, Color.Lerp(Paper, new Color(.50f, .54f, .60f, 1f), .45f), disabledWeight);
                    cap = Color.Lerp(cap, new Color(.55f, .58f, .62f, 1f), .35f * disabledWeight);
                    Color backCap = Color.Lerp(Back, new Color(.45f, .45f, .45f, 1f), .30f * disabledWeight);
                    float scale = Vector2.Distance(a, b) / OwnTileWidth;
                    Vector2 shadowOffset = new Vector2(scale, 4f * scale);
                    Vector2 shadowTopLeft = new Vector2(a.x, ta.y) + shadowOffset;
                    Vector2 shadowTopRight = new Vector2(b.x, tb.y) + shadowOffset;
                    DrawStandingShadow(shadowTopLeft, shadowTopRight, c + shadowOffset, d + shadowOffset, standing);
                    Quad(ta, tb, mb, ma, backCap, Color.Lerp(backCap, Seam, .22f));
                    Quad(ma, mb, b, a, cap, surface);
                    Vector2 da = new Vector2(pose.DepthA.X, pose.DepthA.Y), db = new Vector2(pose.DepthB.X, pose.DepthB.Y);
                    Vector2 TopAt(int i) => i == 0 ? a : i == 1 ? b : i == 2 ? c : d;
                    Vector2 DepthAt(int i) => i == 0 ? da : i == 1 ? db : i == 2 ? bc : bd;
                    float detailScale = handReorder ? Skin.scales[0] : Mathf.Lerp(Skin.scales[0], Skin.scales[track.Plan.ScreenSeat + (track.Plan.MeldGroup >= 0 ? 8 : 4)], sample.Progress);
                    _lineFeatherScale = detailScale;
                    for (int edge = 0; !handReorder && edge < 4; edge++)
                    {
                        int next = (edge + 1) % 4;
                        Vector2 x = TopAt(edge), y = TopAt(next), z = DepthAt(edge);
                        bool exposed = track.Plan.MeldGroup >= 0 || V3MotionContour.ExposedRiverEdge(edge, track.Plan.RiverIndex, Model.Public[track.Plan.ScreenSeat].River.Count);
                        if (V3MotionContour.Visible(new V3MotionPoint(x.x, x.y), new V3MotionPoint(y.x, y.y), new V3MotionPoint(z.x, z.y), exposed))
                        {
                            DrawPileEdge(x, y, DepthAt(next), z, false, detailScale);
                            Vector2 following = TopAt((next + 1) % 4), lower = DepthAt(next);
                            if ((following.x - y.x) * (lower.y - y.y) - (following.y - y.y) * (lower.x - y.x) >= 0f)
                                Line(y, lower, Seam, .48f * detailScale);
                        }
                    }
                    int visibleFace = track.Plan.EndFace < 0 && sample.Progress >= .5f ? -1 : track.Plan.Face;
                    Color fill = visibleFace < 0 ? Back : IsShinyTile(visibleFace) ? Color.Lerp(surface, new Color(.82f, .86f, .92f, 1f), .36f) : surface;
                    Quad(a, b, c, d, fill, Color.Lerp(fill, Color.black, Mathf.Lerp(.065f, .05f, sample.Progress)));
                    bool rotated = track.Plan.EndSideways || (track.Plan.MeldGroup >= 0 && track.Plan.ScreenSeat >= 0 &&
                        track.Plan.MeldGroup < Model.Public[track.Plan.ScreenSeat].Groups.Count &&
                        Model.Public[track.Plan.ScreenSeat].Groups[track.Plan.MeldGroup].Called == track.Plan.MeldSlot);
                    float turn = rotated ? track.Plan.GlyphTurn(sample.Progress) : 0f;
                    Glyph(Vector2.Lerp(a, d, turn), Vector2.Lerp(b, a, turn), Vector2.Lerp(c, b, turn), Vector2.Lerp(d, c, turn),
                        visibleFace, tint: Color.Lerp(Color.white, new Color(.62f, .65f, .70f, 1f), disabledWeight));
                    if (visibleFace >= 0 && IsShinyTile(visibleFace)) SweepQuad(a, b, c, d, intensity: Mathf.Lerp(1f, .55f, disabledWeight));
                    float handMark = handReorder ? (track.Plan.EndMarked ? 1f : 0f) : track.Plan.StartMarkOpacity(sample.Progress);
                    float riverMark = handReorder ? 0f : track.Plan.EndMarkOpacity(sample.Progress);
                    float badgeAlpha = MarkPulseIds != null && MarkPulseIds.Contains(track.Plan.TileId) ? MarkPulseBadgeOpacity : 1f;
                    if (visibleFace >= 0 && handMark > 0f) DrawHandMarkOverlay(a, b, c, d, handMark * badgeAlpha, detailScale);
                    if (visibleFace >= 0 && riverMark > 0f) DrawTileMarkOverlay(a, b, c, d, riverMark * badgeAlpha, detailScale);
                    if (visibleFace >= 0 && track.Plan.EndMarked && MarkPulseIds != null && MarkPulseIds.Contains(track.Plan.TileId) && MarkPulseOpacity > 0f)
                    { Outline(a, b, c, d, new Color(MarkAmber.r, MarkAmber.g, MarkAmber.b, MarkPulseOpacity), 2f); LastMarkPulseCount++; }
                    if (!handReorder && sample.Progress > 0f)
                        Outline(a, b, c, d, new Color(Seam.r, Seam.g, Seam.b, Seam.a * sample.Progress), .65f * detailScale);
                    Line(ta, tb, Color.Lerp(backCap, Seam, .35f) * new Color(1f, 1f, 1f, standing), .8f * detailScale);
                    Line(a, b, new Color(1f, 1f, 1f, .6f * standing), detailScale);
                    Line(d, c, startSeam, detailScale);
                    Line(ta, a, startSeam, .64f * detailScale);
                    Line(a, d, startSeam, 1.12f * detailScale);
                    Line(tb, b, startSeam, .64f * detailScale);
                    Line(b, c, startSeam, 1.12f * detailScale);
                    if (track.Plan.ScreenSeat > 0 && (track.Plan.MeldGroup >= 0 || track.Plan.Kind == V3MotionKind.Discard))
                        PublicCallRendered?.Invoke(track.Plan.EventSeq, track.Plan.EventOrdinal, track.Plan.ScreenSeat);
                    if ((track.Plan.MeldGroup >= 0 || track.Plan.Kind == V3MotionKind.Discard) && PublicTileDrawn != null)
                        PublicTileDrawn(new V3PublicTileDraw(PublicDrawRevision, true, track.Plan.EventSeq, track.Plan.EventOrdinal,
                            track.Plan.ScreenSeat, track.Plan.MeldGroup, track.Plan.MeldSlot, track.Plan.TileId, false, track.Plan.EndSideways, pose));
                }
                if (AnonymousKan != null && AnonymousKan.Active(MotionNow))
                {
                    for (int i = 0; i < 4; i++)
                    {
                        V3MotionPose p = AnonymousKan.Sample(i, MotionNow);
                        Vector2 a = new Vector2(p.A.X, p.A.Y), b = new Vector2(p.B.X, p.B.Y);
                        Vector2 c = new Vector2(p.C.X, p.C.Y), d = new Vector2(p.D.X, p.D.Y);
                        Vector2 bc = new Vector2(p.BottomC.X, p.BottomC.Y), bd = new Vector2(p.BottomD.X, p.BottomD.Y);
                        Quad(d, c, bc, bd, Edge, Color.Lerp(Edge, Back, .5f));
                        Quad(a, b, c, d, Back, Color.Lerp(Back, Color.black, .08f));
                        Outline(a, b, c, d, Seam, .8f);
                        LastMotionTileCount++;
                        PublicTileDrawn?.Invoke(new V3PublicTileDraw(PublicDrawRevision, true, AnonymousKan.Sequence, AnonymousKan.Ordinal,
                            AnonymousKan.ScreenSeat, AnonymousKan.Group, i, null, true, false, p));
                    }
                    PublicCallRendered?.Invoke(AnonymousKan.Sequence, AnonymousKan.Ordinal, AnonymousKan.ScreenSeat);
                }
                if (PublicDraw != null && PublicDraw.Active(MotionNow))
                {
                    V3MotionPose back = PublicDraw.Sample(MotionNow);
                    int seat = PublicDraw.ScreenSeat;
                    if (TryOpponentDrawFace(seat, out V3MotionPose end))
                    {
                        _motionVertexOffset = new Vector2(back.A.X - end.A.X, back.A.Y - end.A.Y);
                        group = seat;
                        int n = Model.Public[seat].Count - 1;
                        if (seat == 2) Standing(755f - 26.6f * n - 38.6f, 14f, 1, true);
                        else Side(seat, n + .55f, 1);
                        group = -1;
                        _motionVertexOffset = Vector2.zero;
                        LastMotionTileCount++;
                    }
                }
                if (LandingFlash is V3MotionPose flash && LandingFlashOpacity > 0f)
                    Outline(new Vector2(flash.A.X, flash.A.Y), new Vector2(flash.B.X, flash.B.Y),
                        new Vector2(flash.C.X, flash.C.Y), new Vector2(flash.D.X, flash.D.Y),
                        new Color(Gold.r, Gold.g, Gold.b, Gold.a * LandingFlashOpacity), 2.2f);
                if (WinningSource is V3MotionPose win)
                    Outline(new Vector2(win.A.X, win.A.Y), new Vector2(win.B.X, win.B.Y),
                        new Vector2(win.C.X, win.C.Y), new Vector2(win.D.X, win.D.Y), Gold, 2.2f);
                return;
            }
            if (HandOnlyLayer)
            {
                if (RenderOwnHand) { group = 0; Own(); }
                group = -1;
                return;
            }
            Center();
            OpeningWall();
            if (WinningSeat >= 0 && WinningSeat < 4)
            {
                Vector2 p = WindPoint(WinningSeat);
                Outline(p + new Vector2(-18, -18), p + new Vector2(18, -18),
                    p + new Vector2(18, 18), p + new Vector2(-18, 18), Gold, 2f);
            }
            if (WinningSourceSeat >= 0 && WinningSourceSeat < 4 && WinningSourceSeat != WinningSeat)
            {
                Vector2 p = WindPoint(WinningSourceSeat);
                Outline(p + new Vector2(-18, -18), p + new Vector2(18, -18),
                    p + new Vector2(18, 18), p + new Vector2(-18, 18), C(0x73e8ef), 2f);
            }
            DoraSlots();
            for (int s = 0; s < 4; s++)
            {
                group = s + 4;
                River(s, Model.Public[s]);
                group = s + 8;
                Melds(s, Model.Public[s]);
                if (s != 0)
                {
                    group = s;
                    if (!DrawShowdown(s)) Opponent(s, Model.Public[s]);
                }
            }
            group = -1;
            if (Model.LatestDiscardSeat >= 0 && Model.LatestDiscardSeat < 4 && Model.LatestDiscardIndex >= 0 &&
                !IsRiverSlotHidden(Model.LatestDiscardSeat, Model.LatestDiscardIndex) &&
                TryRiverFace(Model.LatestDiscardSeat, Model.LatestDiscardIndex, out V3MotionPose latest))
            {
                Outline(new Vector2(latest.A.X, latest.A.Y), new Vector2(latest.B.X, latest.B.Y),
                    new Vector2(latest.C.X, latest.C.Y), new Vector2(latest.D.X, latest.D.Y), Gold, 1.4f);
            }
            if (RenderOwnHand && !HideOwnHand)
            {
                group = 0;
                if (!DrawShowdown(0)) Own();
            }
            group = -1;
        }
    }
}
