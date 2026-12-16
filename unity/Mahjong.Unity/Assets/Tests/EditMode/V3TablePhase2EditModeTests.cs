#nullable enable
using System;
using System.Collections.Generic;
using System.Reflection;
using Mahjong.Client;
using Mahjong.Unity.Table;
using Mahjong.Unity.UI.Prototype;
using NUnit.Framework;
using UnityEngine;
using UnityEngine.UI;

namespace Mahjong.Unity.Tests.EditMode
{
    [TestFixture]
    public sealed class V3TablePhase2EditModeTests
    {
        private static readonly MethodInfo PopulateMethod = typeof(V3TableGraphic).GetMethod(
            "OnPopulateMesh",
            BindingFlags.NonPublic | BindingFlags.Instance,
            null,
            new[] { typeof(VertexHelper) },
            null)!;

        [Test]
        public void V3TableGraphic_OwnHandAfterMelds_SharedLayoutMatchesMeshAndHitTestAcrossScales()
        {
            var canvasGo = new GameObject("V3HitCanvas", typeof(RectTransform), typeof(Canvas));
            var graphicGo = new GameObject("V3HitGraphic", typeof(RectTransform), typeof(CanvasRenderer));
            graphicGo.transform.SetParent(canvasGo.transform, false);
            var dummy = new Texture2D(1, 1);

            try
            {
                var canvas = canvasGo.GetComponent<Canvas>();
                canvas.renderMode = RenderMode.ScreenSpaceOverlay;
                var graphic = graphicGo.AddComponent<V3TableGraphic>();
                graphic.RenderOwnHand = true;
                graphic.Perspective = true;
                graphic.InitTextureForTest(dummy);
                graphic.Model.HasBoardData = true;

                int[] closedCounts = { 13, 10, 7, 4, 1 };
                Vector2[] sizes =
                {
                    new Vector2(1080f, 600f),
                    new Vector2(1280f, 720f),
                    new Vector2(1024f, 768f),
                    new Vector2(2560f, 1080f),
                    new Vector2(1920f, 1080f)
                };

                foreach (int count in closedCounts)
                {
                    foreach (bool hasDrawn in new[] { true, false })
                    {
                        graphic.Model.Hand.Clear();
                        for (int i = 0; i < count; i++) graphic.Model.Hand.Add(i % 34);
                        graphic.Model.Drawn = hasDrawn ? 34 : -1;
                        graphic.Model.Selected = hasDrawn ? count : count - 1;
                        graphic.Model.Skin.scales[0] = 0.96f;
                        graphic.Model.Skin.offsets[0] = new Vector2(8f, -4f);

                        foreach (Vector2 size in sizes)
                        {
                            graphic.rectTransform.sizeDelta = size;
                            graphic.rectTransform.anchoredPosition = Vector2.zero;
                            Canvas.ForceUpdateCanvases();
                            Rect r = graphic.rectTransform.rect;

                            int total = count + (hasDrawn ? 1 : 0);
                            for (int slot = 0; slot < total; slot++)
                            {
                                Assert.IsTrue(graphic.TryGetOwnTileTableRect(slot, out Rect tableRect),
                                    $"Slot {slot} missing for count={count}, hasDrawn={hasDrawn}");
                                Assert.IsTrue(graphic.TryGetOwnTileNormalizedAnchors(slot, out Vector2 aMin, out Vector2 aMax));
                                Assert.That(aMin.x, Is.InRange(0f, 1f));
                                Assert.That(aMax.x, Is.InRange(0f, 1f));
                                Assert.Greater(aMax.x, aMin.x);
                                Assert.Greater(aMax.y, aMin.y);

                                // Compute screen center of the tableRect via graphic RectTransform
                                Vector2 localCenter = new Vector2(
                                    r.xMin + tableRect.center.x * r.width / V3TableGraphic.TableDesignWidth,
                                    r.yMax - tableRect.center.y * r.height / V3TableGraphic.TableDesignHeight);
                                Vector2 screenCenter = RectTransformUtility.WorldToScreenPoint(
                                    null, graphic.rectTransform.TransformPoint(localCenter));

                                Assert.IsTrue(graphic.TryHitTestOwnTile(screenCenter, null, out int hitSlot),
                                    $"Hit test failed at slot={slot} size={size} count={count}");
                                Assert.AreEqual(slot, hitSlot,
                                    $"Wrong slot hit at size={size} count={count} hasDrawn={hasDrawn}");
                            }

                            // Verify exact hexagonal outline hits vs bounding-box dead gaps:
                            // 1) Leftmost closed tile's upper-left blank corner outside topLeft-faceLeft slant must NOT hit.
                                if (graphic.TryGetOwnTileTableRect(0, out Rect firstRect) && count > 0)
                                {
                                    Vector2 firstBlankLocal = new Vector2(
                                        r.xMin + (firstRect.xMin + 0.15f) * r.width / V3TableGraphic.TableDesignWidth,
                                        r.yMax - (firstRect.yMin + 1.5f) * r.height / V3TableGraphic.TableDesignHeight);
                                    Vector2 firstBlankScreen = RectTransformUtility.WorldToScreenPoint(
                                        null, graphic.rectTransform.TransformPoint(firstBlankLocal));
                                    Assert.IsFalse(graphic.TryHitTestOwnTile(firstBlankScreen, null, out _),
                                        $"Upper-left blank corner outside first cap slant must not hit (size={size}).");
                                }

                                // 2) Drawn tile's slanted upper-left cap at y=BaseY+1.5 must hit the drawn slot.
                                if (hasDrawn &&
                                    V3TableGraphic.TryComputeOwnTileOutline(
                                        count, count, true, graphic.Model.Selected,
                                        out Vector2 dTopLeft, out _, out _, out Vector2 dFaceLeft, out _, out _))
                                {
                                    float tCap = 0.25f;
                                    Vector2 capSampleRaw = Vector2.Lerp(dTopLeft, dFaceLeft, tCap) + new Vector2(0.15f, 0f);
                                    Vector2 capSample = V3TableGraphic.MapPoint(0, capSampleRaw, graphic.Model.Skin);
                                    Vector2 capLocal = new Vector2(
                                        r.xMin + capSample.x * r.width / V3TableGraphic.TableDesignWidth,
                                        r.yMax - capSample.y * r.height / V3TableGraphic.TableDesignHeight);
                                    Vector2 capScreen = RectTransformUtility.WorldToScreenPoint(
                                        null, graphic.rectTransform.TransformPoint(capLocal));
                                    Assert.IsTrue(graphic.TryHitTestOwnTile(capScreen, null, out int capHit),
                                        $"Slanted left cap of drawn tile must hit drawn slot (size={size}).");
                                    Assert.AreEqual(count, capHit);

                                    Vector2 outsideCapRaw = Vector2.Lerp(dTopLeft, dFaceLeft, tCap) - new Vector2(0.35f, 0f);
                                    Vector2 outsideCap = V3TableGraphic.MapPoint(0, outsideCapRaw, graphic.Model.Skin);
                                    Vector2 outsideLocal = new Vector2(
                                        r.xMin + outsideCap.x * r.width / V3TableGraphic.TableDesignWidth,
                                        r.yMax - outsideCap.y * r.height / V3TableGraphic.TableDesignHeight);
                                    Vector2 outsideScreen = RectTransformUtility.WorldToScreenPoint(
                                        null, graphic.rectTransform.TransformPoint(outsideLocal));
                                    Assert.IsFalse(graphic.TryHitTestOwnTile(outsideScreen, null, out _),
                                        $"Blank space immediately left of drawn cap slant must not hit (size={size}).");
                                }

                                // 3) Space directly below lifted selected tile must NOT hit that lifted tile.
                                if (graphic.TryGetOwnTileTableRect(graphic.Model.Selected, out Rect selRect))
                                {
                                    Vector2 underSelLocal = new Vector2(
                                        r.xMin + selRect.center.x * r.width / V3TableGraphic.TableDesignWidth,
                                        r.yMax - (selRect.yMax + V3TableGraphic.OwnSelectedLift * 0.5f) * r.height / V3TableGraphic.TableDesignHeight);
                                    Vector2 underSelScreen = RectTransformUtility.WorldToScreenPoint(
                                        null, graphic.rectTransform.TransformPoint(underSelLocal));
                                    Assert.IsFalse(graphic.TryHitTestOwnTile(underSelScreen, null, out _),
                                        $"Empty space vacated beneath lifted selected tile must not hit (size={size}).");
                                }

                            // Verify 12-unit gap between last closed tile and drawn tile does NOT hit either tile.
                            if (hasDrawn)
                            {
                                Assert.IsTrue(graphic.TryGetOwnTileTableRect(count - 1, out Rect lastClosed));
                                Assert.IsTrue(graphic.TryGetOwnTileTableRect(count, out Rect drawnRect));
                                float gapCenterTableX = (lastClosed.xMax + drawnRect.xMin) * 0.5f;
                                float gapCenterTableY = drawnRect.center.y;
                                Vector2 gapLocal = new Vector2(
                                    r.xMin + gapCenterTableX * r.width / V3TableGraphic.TableDesignWidth,
                                    r.yMax - gapCenterTableY * r.height / V3TableGraphic.TableDesignHeight);
                                Vector2 gapScreen = RectTransformUtility.WorldToScreenPoint(
                                    null, graphic.rectTransform.TransformPoint(gapLocal));
                                Assert.IsFalse(graphic.TryHitTestOwnTile(gapScreen, null, out _),
                                    $"Gap between closed hand and drawn tile must not hit (count={count}, size={size}).");
                            }
                        }
                    }
                }
            }
            finally
            {
                UnityEngine.Object.DestroyImmediate(canvasGo);
                UnityEngine.Object.DestroyImmediate(dummy);
            }
        }

        [Test]
        public void V3TableGraphic_DisabledAndReplaceableSurfaceColors_RenderDistinctly()
        {
            var go = new GameObject("V3DisabledColors", typeof(RectTransform), typeof(CanvasRenderer));
            var dummy = new Texture2D(1, 1);
            try
            {
                var graphic = go.AddComponent<V3TableGraphic>();
                graphic.rectTransform.sizeDelta = new Vector2(1080f, 600f);
                graphic.RenderOwnHand = true;
                graphic.InitTextureForTest(dummy);
                graphic.Model.HasBoardData = true;
                graphic.Model.Hand.AddRange(new[] { 0, 1, 2, 3 });
                graphic.Model.HandDisabled.AddRange(new[] { false, true, true, false });
                graphic.Model.Drawn = 4;
                graphic.Model.DrawnDisabled = true;

                using var vh = new VertexHelper();
                PopulateMethod.Invoke(graphic, new object[] { vh });

                // Find face glyph quads for tile 0 (enabled) vs tile 1 (disabled)
                Color enabledGlyphColor = default;
                Color disabledGlyphColor = default;
                var v = new UIVertex();
                for (int i = 0; i + 3 < vh.currentVertCount; i += 4)
                {
                    vh.PopulateUIVertex(ref v, i + 1); // uv.max
                    Rect uv0 = V3FaceSheet.UV(0, 0);
                    Rect uv1 = V3FaceSheet.UV(1, 0);
                    if (Mathf.Abs(v.uv0.x - uv0.xMax) < 0.0002f && Mathf.Abs(v.uv0.y - uv0.yMax) < 0.0002f)
                        enabledGlyphColor = v.color;
                    if (Mathf.Abs(v.uv0.x - uv1.xMax) < 0.0002f && Mathf.Abs(v.uv0.y - uv1.yMax) < 0.0002f)
                        disabledGlyphColor = v.color;
                }

                Assert.Greater(enabledGlyphColor.r, 0.95f);
                Assert.Less(disabledGlyphColor.r, 0.75f, "Disabled hand tile glyph must be dimmed.");

                // Replaceable face/edge/back presets
                graphic.Model.Skin.face = 2;
                graphic.Model.Skin.edge = 1;
                graphic.Model.Skin.back = 2;
                graphic.Model.HandDisabled.Clear();
                graphic.Model.DrawnDisabled = false;
                using var vhAlt = new VertexHelper();
                PopulateMethod.Invoke(graphic, new object[] { vhAlt });
                bool foundAltFaceUv = false;
                for (int i = 0; i + 3 < vhAlt.currentVertCount; i += 4)
                {
                    vhAlt.PopulateUIVertex(ref v, i + 1);
                    Rect uvAlt = V3FaceSheet.UV(0, 2);
                    if (Mathf.Abs(v.uv0.x - uvAlt.xMax) < 0.0002f && Mathf.Abs(v.uv0.y - uvAlt.yMax) < 0.0002f)
                    {
                        foundAltFaceUv = true;
                        break;
                    }
                }
                Assert.IsTrue(foundAltFaceUv, "Replacing Skin.face preset must switch glyph UV style.");
            }
            finally
            {
                UnityEngine.Object.DestroyImmediate(go);
                UnityEngine.Object.DestroyImmediate(dummy);
            }
        }

        [Test]
        public void V3TableGraphic_RiverWrapOver18AndClaimedTileRemoval_DoesNotShrinkOrGhost()
        {
            var go = new GameObject("V3RiverWrap", typeof(RectTransform), typeof(CanvasRenderer));
            var dummy = new Texture2D(1, 1);
            try
            {
                var graphic = go.AddComponent<V3TableGraphic>();
                graphic.rectTransform.sizeDelta = new Vector2(1080f, 600f);
                graphic.RenderOwnHand = false;
                graphic.Perspective = true;
                graphic.InitTextureForTest(dummy);
                graphic.Model.HasBoardData = true;

                for (int s = 0; s < 4; s++)
                {
                    for (int r = 0; r < 25; r++)
                        graphic.Model.Public[s].River.Add(r % 34);
                }
                graphic.Model.Public[0].Marker = 20; // 20th discard on 4th row is riichi sideways

                using var vh25 = new VertexHelper();
                PopulateMethod.Invoke(graphic, new object[] { vh25 });
                var v = new UIVertex();
                for (int i = 0; i < vh25.currentVertCount; i++)
                {
                    vh25.PopulateUIVertex(ref v, i);
                    Assert.IsTrue(graphic.rectTransform.rect.Contains(v.position),
                        $"River vertex {i} out of bounds with 25 discards: {v.position}");
                }

                // Measure bottom river un-shrunk row 0 vs row 3 tile face widths
                float row0Width = 0f;
                float row3Width = 0f;
                graphic.Model.Public[1].River.Clear();
                graphic.Model.Public[2].River.Clear();
                graphic.Model.Public[3].River.Clear();
                graphic.Model.Public[0].River.Clear();
                for (int r = 0; r < 20; r++) graphic.Model.Public[0].River.Add(r); // unique face indices 0..19
                graphic.Model.Public[0].Marker = 0;

                using var vhRowCheck = new VertexHelper();
                PopulateMethod.Invoke(graphic, new object[] { vhRowCheck });
                var v0 = new UIVertex();
                var v1 = new UIVertex();
                for (int i = 0; i + 3 < vhRowCheck.currentVertCount; i += 4)
                {
                    vhRowCheck.PopulateUIVertex(ref v0, i);
                    vhRowCheck.PopulateUIVertex(ref v1, i + 1);
                    Rect uvFirst = V3FaceSheet.UV(0, 0);
                    Rect uvLast = V3FaceSheet.UV(19, 0);
                    if (Mathf.Abs(v1.uv0.x - uvFirst.xMax) < 0.0002f && Mathf.Abs(v1.uv0.y - uvFirst.yMax) < 0.0002f)
                        row0Width = Mathf.Abs(v1.position.x - v0.position.x);
                    if (Mathf.Abs(v1.uv0.x - uvLast.xMax) < 0.0002f && Mathf.Abs(v1.uv0.y - uvLast.yMax) < 0.0002f)
                        row3Width = Mathf.Abs(v1.position.x - v0.position.x);
                }
                Assert.Greater(row0Width, 10f);
                // Under perspective, nearer row 3 is slightly wider (never shrunk!) than row 0.
                Assert.GreaterOrEqual(row3Width, row0Width, "4th river row must not shrink tiles.");

                // Strict 6-tiles-per-row contract across thresholds 6, 7, 18, 19, 24, 25, 28
                int[] countsToCheck = { 6, 7, 18, 19, 24, 25, 28 };
                foreach (int riverCount in countsToCheck)
                {
                    for (int seat = 0; seat < 4; seat++)
                    {
                        for (int k = 0; k < 4; k++) graphic.Model.Public[k].River.Clear();
                        for (int k = 0; k < 4; k++) graphic.Model.Public[k].Marker = 0;
                        for (int r = 0; r < riverCount; r++) graphic.Model.Public[seat].River.Add(r % 34);

                        using var vhLen = new VertexHelper();
                        PopulateMethod.Invoke(graphic, new object[] { vhLen });
                        var faceCenters = new List<float>();
                        var va = new UIVertex();
                        var vb = new UIVertex();
                        var vc = new UIVertex();
                        for (int i = 0; i + 3 < vhLen.currentVertCount; i += 4)
                        {
                            vhLen.PopulateUIVertex(ref va, i);
                            vhLen.PopulateUIVertex(ref vb, i + 1);
                            vhLen.PopulateUIVertex(ref vc, i + 2);
                            // Face glyph quads have non-zero UV area (V3FaceSheet.White is zero-area).
                            if (Mathf.Abs(vb.uv0.x - va.uv0.x) > 0.001f)
                            {
                                float primaryCoord = (seat == 1 || seat == 3)
                                    ? (va.position.x + vc.position.x) * 0.5f
                                    : (va.position.y + vc.position.y) * 0.5f;
                                faceCenters.Add(primaryCoord);
                            }
                        }
                        Assert.AreEqual(riverCount, faceCenters.Count, $"Seat {seat} count={riverCount} must render every discard.");
                        faceCenters.Sort();
                        var rowCounts = new List<int>();
                        float? prevCoord = null;
                        int curCount = 0;
                        foreach (float coord in faceCenters)
                        {
                            // Compare consecutive sorted coordinates so perspective slant across 6 tiles (~2.5px/step)
                            // stays grouped while inter-row gaps (>20px) cleanly separate rows/columns.
                            if (!prevCoord.HasValue || Mathf.Abs(coord - prevCoord.Value) > 12f)
                            {
                                if (prevCoord.HasValue) rowCounts.Add(curCount);
                                curCount = 1;
                            }
                            else
                            {
                                curCount++;
                            }
                            prevCoord = coord;
                        }
                        if (prevCoord.HasValue) rowCounts.Add(curCount);
                        int expectedRows = (riverCount + 5) / 6;
                        Assert.AreEqual(expectedRows, rowCounts.Count, $"Seat {seat} count={riverCount} row count mismatch.");
                        foreach (int rc in rowCounts)
                        {
                            Assert.LessOrEqual(rc, 6, $"Seat {seat} count={riverCount} exceeded 6 tiles in one row: [{string.Join(",", rowCounts)}]");
                        }
                    }
                }

                // Restore 20-tile bottom river before claimed removal check
                for (int k = 0; k < 4; k++) graphic.Model.Public[k].River.Clear();
                for (int r = 0; r < 20; r++) graphic.Model.Public[0].River.Add(r);

                // Claimed discard removal: remove tile 19, vertex count drops cleanly with 0 ghost quads for face 19.
                graphic.Model.Public[0].River.RemoveAt(19);
                using var vhClaimed = new VertexHelper();
                PopulateMethod.Invoke(graphic, new object[] { vhClaimed });
                Assert.Less(vhClaimed.currentVertCount, vhRowCheck.currentVertCount);
                for (int i = 0; i + 3 < vhClaimed.currentVertCount; i += 4)
                {
                    vhClaimed.PopulateUIVertex(ref v1, i + 1);
                    Rect uvRemoved = V3FaceSheet.UV(19, 0);
                    bool isRemoved = Mathf.Abs(v1.uv0.x - uvRemoved.xMax) < 0.0002f &&
                                     Mathf.Abs(v1.uv0.y - uvRemoved.yMax) < 0.0002f;
                    Assert.IsFalse(isRemoved, "Claimed discard must leave zero ghost quads in river.");
                }
            }
            finally
            {
                UnityEngine.Object.DestroyImmediate(go);
                UnityEngine.Object.DestroyImmediate(dummy);
            }
        }

        [Test]
        public void PlayerTableV3Mapper_AllMeldKindsAndSortOrder_PreservesRedFivesAndPrivacy()
        {
            var scores = new[]
            {
                new PlayerTableScore(0, 25000), new PlayerTableScore(1, 25000),
                new PlayerTableScore(2, 25000), new PlayerTableScore(3, 25000)
            };
            var board = new PlayerBoardState(
                true, PlayerGamePhase.Discard, 0, 0, 0, 0, 0, 0, 40,
                new uint[] { 0u }, scores, null, false, false, string.Empty,
                Array.Empty<PlayerTableScore>(), Array.Empty<int>(), string.Empty);

            var seats = new[]
            {
                new PlayerSeatState(0, true, 4u, false, Array.Empty<PlayerDiscardState>(),
                    new[]
                    {
                        new PlayerMeldState(PlayerMeldKind.Chi, new uint[] { 0, 4, 8 }, 4u, 3, false),
                        new PlayerMeldState(PlayerMeldKind.Pon, new uint[] { 16, 17, 19 }, 19u, 2, false),
                        new PlayerMeldState(PlayerMeldKind.ClosedKan, new uint[] { 108, 109, 110, 111 }, null, -1, false)
                    }, true),
                new PlayerSeatState(1, true, 7u, false, Array.Empty<PlayerDiscardState>(),
                    new[]
                    {
                        new PlayerMeldState(PlayerMeldKind.OpenKan, new uint[] { 36, 37, 38, 39 }, 39u, 2, false),
                        new PlayerMeldState(PlayerMeldKind.ClosedKan, Array.Empty<uint>(), null, -1, true, 0)
                    }, false),
                new PlayerSeatState(2, true, 13u, false, Array.Empty<PlayerDiscardState>(),
                    Array.Empty<PlayerMeldState>(), false),
                new PlayerSeatState(3, true, 10u, false, Array.Empty<PlayerDiscardState>(),
                    new[]
                    {
                        new PlayerMeldState(PlayerMeldKind.AddedKan, new uint[] { 52, 53, 54, 55 }, 52u, 2, false)
                    }, false)
            };

            // Unsorted closed hand containing red fives (91u, 19u) and duplicates (1u, 0u)
            var own = new PlayerOwnState(
                0, "r1", new uint[] { 91, 1, 19, 0 }, 55u,
                Array.Empty<uint>(), Array.Empty<uint>(), false, null,
                Array.Empty<PlayerLegalActionState>(), null, new PlayerControlState(1, false, 1));
            var identity = new PlayerTableIdentity(1, "s1", "rm1", "r1", PlayerTableRole.Player, 0,
                1, 1, 1, 1, 1, 1, 1, true, "rm1:seat:0");
            var view = new PlayerTableViewState(identity, TableConnectionState.Ready, board, seats, own,
                Array.Empty<PlayerClockState>(), false, Array.Empty<string>());

            V3TableRenderState unsorted = PlayerTableV3Mapper.Map(view, null, sortOwnHand: false);
            CollectionAssert.AreEqual(new[] { 35, 0, 34, 0 }, unsorted.Hand);
            Assert.AreEqual(36, unsorted.Drawn);

            V3TableRenderState sorted = PlayerTableV3Mapper.Map(view, null, sortOwnHand: true);
            CollectionAssert.AreEqual(new[] { 0, 0, 34, 35 }, sorted.Hand);
            Assert.AreEqual(36, sorted.Drawn);
            // Authoritative closed tiles must remain untouched
            CollectionAssert.AreEqual(new uint[] { 91, 1, 19, 0 }, view.Own!.ClosedTiles);

            // Screen seat 0 = own (3 melds), screen seat 3 = abs 1 (OpenKan from abs 2 -> Shimocha -> calledIndex 3; + ClosedKan placeholder)
            Assert.AreEqual(3, sorted.Public[0].Groups.Count);
            Assert.AreEqual(0, sorted.Public[0].Groups[0].Called); // abs 3 -> Left of abs 0
            Assert.AreEqual(1, sorted.Public[0].Groups[1].Called); // abs 2 -> Across of abs 0
            Assert.AreEqual(-1, sorted.Public[0].Groups[2].Called); // own ClosedKan

            Assert.AreEqual(2, sorted.Public[3].Groups.Count);
            Assert.AreEqual(3, sorted.Public[3].Groups[0].Called, "OpenKan from Shimocha (abs 2 for abs 1) must turn 4th tile.");
            CollectionAssert.AreEqual(new[] { -1, -1, -1, -1 }, sorted.Public[3].Groups[1].Values, "Opponent ClosedKan must stay concealed.");

            // Screen seat 1 = abs 3 (AddedKan with red sou5r added)
            Assert.AreEqual(1, sorted.Public[1].Groups.Count);
            Assert.IsTrue(sorted.Public[1].Groups[0].Added);
            Assert.AreEqual(36, sorted.Public[1].Groups[0].AddedValue);
        }

        [Test]
        public void V3TableView_SyncOwnHandSlots_MatchesGraphicAndClearsOnEmptyOrSpectator()
        {
            var go = new GameObject("V3ViewSlotsTest", typeof(RectTransform));
            try
            {
                var viewComp = go.AddComponent<V3TableView>();
                V3TableResources res = V3TableThemeLoader.Load();
                viewComp.Initialize(res, null, renderOwnHand: true);
                Assert.IsTrue(viewComp.Graphic!.RenderOwnHand);
                Assert.AreEqual(0, viewComp.ActiveOwnSlotCount);

                var state = new V3TableRenderState { HasBoardData = true, Drawn = 34, Selected = 1 };
                state.Hand.AddRange(new[] { 0, 1, 2, 3, 4, 5, 6, 7, 8, 9 });
                state.HandMarked.AddRange(new[] { false, true, false, false, false, false, false, false, false, false });
                state.DrawnMarked = true;
                viewComp.ApplyState(state);

                Assert.AreEqual(11, viewComp.ActiveOwnSlotCount);
                Assert.IsTrue(viewComp.GetOwnSlotButton(1)!.transform.Find("V3OwnTileMarkBadge")!.gameObject.activeSelf);
                Assert.IsTrue(viewComp.GetOwnSlotButton(10)!.transform.Find("V3OwnTileMarkBadge")!.gameObject.activeSelf);
                Assert.IsFalse(viewComp.GetOwnSlotButton(11)!.gameObject.activeSelf);

                // Slot 1 lifted anchorMin.y must be higher than Slot 0 anchorMin.y
                var rt0 = (RectTransform)viewComp.GetOwnSlotButton(0)!.transform;
                var rt1 = (RectTransform)viewComp.GetOwnSlotButton(1)!.transform;
                Assert.Greater(rt1.anchorMin.y, rt0.anchorMin.y);

                // Spectator / ClearOwnHand clears all hit slots
                viewComp.ClearOwnHand();
                Assert.AreEqual(0, viewComp.ActiveOwnSlotCount);
            }
            finally
            {
                UnityEngine.Object.DestroyImmediate(go);
            }
        }

        [Test]
        public void V3TableGraphic_OwnHand_TwoToneTopEdgeColorsAndDisabledInteractableSync()
        {
            var go = new GameObject("V3EdgeColorsAndInteractable", typeof(RectTransform), typeof(CanvasRenderer));
            var dummy = new Texture2D(1, 1);
            try
            {
                var viewComp = go.AddComponent<V3TableView>();
                V3TableResources res = V3TableThemeLoader.Load();
                viewComp.Initialize(res, null, renderOwnHand: true);
                var graphic = viewComp.Graphic!;
                graphic.rectTransform.sizeDelta = new Vector2(1080f, 600f);
                graphic.InitTextureForTest(dummy);

                var state = new V3TableRenderState
                {
                    HasBoardData = true,
                    Drawn = 34,
                    DrawnDisabled = true,
                    Skin = res.DefaultAppearance
                };
                state.Hand.AddRange(new[] { 0, 1, 2, 3 });
                state.HandDisabled.AddRange(new[] { false, true, false, false });
                viewComp.ApplyState(state);

                Assert.IsTrue(viewComp.GetOwnSlotButton(0)!.interactable);
                Assert.IsFalse(viewComp.GetOwnSlotButton(1)!.interactable, "Disabled hand slot must disable Button.interactable.");
                Assert.IsFalse(viewComp.GetOwnSlotButton(4)!.interactable, "Disabled drawn slot must disable Button.interactable.");

                // Verify mesh contains yellow far edge and white player-facing cap for enabled & drawn standing bands.
                using var vh = new VertexHelper();
                PopulateMethod.Invoke(graphic, new object[] { vh });
                bool foundBackYellow = false;
                bool foundFrontWhite = false;
                var vTop = new UIVertex();
                var vBot = new UIVertex();
                for (int i = 0; i + 3 < vh.currentVertCount; i += 4)
                {
                    vh.PopulateUIVertex(ref vTop, i);
                    vh.PopulateUIVertex(ref vBot, i + 2);
                    // Only inspect bottom standing hand y region (in RectTransform centered space, y around -200..-270)
                    if (vTop.position.y > -180f) continue;
                    Color c = vTop.color;
                    if (c.r > 0.75f && c.g > 0.45f && c.g < c.r - 0.12f && c.b < 0.35f)
                        foundBackYellow = true;
                    if (c.r > 0.88f && c.g > 0.88f && c.b > 0.85f && vTop.uv0.x == V3FaceSheet.White.x)
                        foundFrontWhite = true;
                }
                Assert.IsTrue(foundBackYellow, "Standing hand top cap must emit yellow far-side edge.");
                Assert.IsTrue(foundFrontWhite, "Standing hand top cap must emit white player-facing edge.");
            }
            finally
            {
                UnityEngine.Object.DestroyImmediate(go);
                UnityEngine.Object.DestroyImmediate(dummy);
            }
        }

        [Test]
        public void PlayerTableV3Mapper_PublicSplitDrawAndAddedKanContract_CoversCallDrawRecoveryAndMalformedOrder()
        {
            var scores = new[]
            {
                new PlayerTableScore(0, 25000), new PlayerTableScore(1, 25000),
                new PlayerTableScore(2, 25000), new PlayerTableScore(3, 25000)
            };
            var pon = new PlayerMeldState(PlayerMeldKind.Pon, new uint[] { 12, 13, 14 }, 14u, 2, false);
            var chi = new PlayerMeldState(PlayerMeldKind.Chi, new uint[] { 0, 4, 8 }, 4u, 1, false);
            var malformedAdded = new PlayerMeldState(PlayerMeldKind.AddedKan, new uint[] { 53, 54, 55, 52 }, 52u, 2, false);
            var missingCalledAdded = new PlayerMeldState(PlayerMeldKind.AddedKan, new uint[] { 52, 53, 54, 55 }, null, 2, false);
            var validAddedRed = new PlayerMeldState(PlayerMeldKind.AddedKan, new uint[] { 16, 17, 18, 19 }, 16u, 2, false);
            var validCalledRed = new PlayerMeldState(PlayerMeldKind.AddedKan, new uint[] { 19, 16, 17, 18 }, 19u, 2, false);

            // 1. After Pon (LastDiscard == null, 11 tiles, currentSeat = 1): opponent must NOT split drawn tile.
            var boardAfterCall = new PlayerBoardState(
                true, PlayerGamePhase.Discard, 0, 0, 0, 0, 0, 1, 50,
                new uint[] { 0u }, scores, null, false, false, string.Empty,
                Array.Empty<PlayerTableScore>(), Array.Empty<int>(), string.Empty);
            var callSeats = new[]
            {
                new PlayerSeatState(0, true, 13u, false, new[] { new PlayerDiscardState(14u, 1, false, false) }, Array.Empty<PlayerMeldState>(), true),
                new PlayerSeatState(1, true, 11u, false, Array.Empty<PlayerDiscardState>(), new[] { pon }, false),
                new PlayerSeatState(2, true, 8u, false, Array.Empty<PlayerDiscardState>(), new[] { chi, pon }, false),
                new PlayerSeatState(3, true, 5u, false, Array.Empty<PlayerDiscardState>(), new[] { chi, pon, malformedAdded, missingCalledAdded }, false)
            };
            var own0 = new PlayerOwnState(0, "r1", new uint[] { 0, 4, 8, 12, 16, 20, 24, 28, 32, 36, 40, 44, 48 }, null,
                Array.Empty<uint>(), Array.Empty<uint>(), false, null, Array.Empty<PlayerLegalActionState>(), null, new PlayerControlState(1, false, 1));
            var id0 = new PlayerTableIdentity(1, "s1", "rm1", "r1", PlayerTableRole.Player, 0, 1, 1, 1, 1, 1, 1, 1, true, "rm1:seat:0");

            V3TableRenderState callMapped = PlayerTableV3Mapper.Map(
                new PlayerTableViewState(id0, TableConnectionState.Ready, boardAfterCall, callSeats, own0, Array.Empty<PlayerClockState>(), false, Array.Empty<string>()),
                null, true, new bool?[] { null, false, null, null });
            int screenSeat1 = PlayerTableV3Mapper.MapAbsoluteSeatToRelative(0, 1);
            int screenSeat2 = PlayerTableV3Mapper.MapAbsoluteSeatToRelative(0, 2);
            int screenSeat3 = PlayerTableV3Mapper.MapAbsoluteSeatToRelative(0, 3);
            Assert.IsFalse(callMapped.Public[screenSeat1].SplitDraw, "Chi/Pon 11-tile hand waiting to discard must NOT split drawn tile.");
            Assert.IsFalse(callMapped.Public[screenSeat2].SplitDraw, "Non-current seat with 8 tiles in recovery must stay unsplit.");
            Assert.IsFalse(callMapped.Public[screenSeat3].SplitDraw, "Non-current seat with 5 tiles must stay unsplit.");
            // Contradictory AddedKan ([3] == CalledTileId) & missing CalledTileId must NOT guess [2].
            Assert.IsFalse(callMapped.Public[screenSeat3].Groups[2].Added, "Contradictory AddedKan order must not invent added tile.");
            Assert.IsFalse(callMapped.Public[screenSeat3].Groups[3].Added, "Missing CalledTileId must not guess added tile.");

            // 2. Normal draw (LastDiscard != null, 11 tiles, currentSeat = 1) AND Rinshan draw override (LastDiscard == null, override = true)
            var boardAfterDraw = new PlayerBoardState(
                true, PlayerGamePhase.Discard, 0, 0, 0, 0, 0, 1, 49,
                new uint[] { 0u }, scores, new PlayerDiscardState(40u, 2, false, false), false, false, string.Empty,
                Array.Empty<PlayerTableScore>(), Array.Empty<int>(), string.Empty);
            V3TableRenderState drawMapped = PlayerTableV3Mapper.Map(
                new PlayerTableViewState(id0, TableConnectionState.Ready, boardAfterDraw, callSeats, own0, Array.Empty<PlayerClockState>(), false, Array.Empty<string>()));
            Assert.IsTrue(drawMapped.Public[screenSeat1].SplitDraw, "Opponent current turn after normal draw must split drawn tile.");

            V3TableRenderState rinshanMapped = PlayerTableV3Mapper.Map(
                new PlayerTableViewState(id0, TableConnectionState.Ready, boardAfterCall, callSeats, own0, Array.Empty<PlayerClockState>(), false, Array.Empty<string>()),
                null, true, new bool?[] { null, true, null, null });
            Assert.IsTrue(rinshanMapped.Public[screenSeat1].SplitDraw, "Confirmed Rinshan draw event hint must split drawn tile.");

            // 3. Cold recovery (LastDiscard == null, override == null, meld present) -> conservative false (counts only)
            V3TableRenderState recoveryMapped = PlayerTableV3Mapper.Map(
                new PlayerTableViewState(id0, TableConnectionState.Ready, boardAfterCall, callSeats, own0, Array.Empty<PlayerClockState>(), false, Array.Empty<string>()));
            Assert.IsFalse(recoveryMapped.Public[screenSeat1].SplitDraw, "Cold recovery with missing draw history must conservatively keep 11 tiles unsplit.");
            Assert.AreEqual(11, recoveryMapped.Public[screenSeat1].Count);

            // 4. Four-seat rotation + red-five AddedKan both directions
            for (int own = 0; own < 4; own++)
            {
                var rotSeats = new[]
                {
                    new PlayerSeatState(0, true, 10u, false, Array.Empty<PlayerDiscardState>(), new[] { validAddedRed }, own == 0),
                    new PlayerSeatState(1, true, 10u, false, Array.Empty<PlayerDiscardState>(), new[] { validCalledRed }, own == 1),
                    new PlayerSeatState(2, true, 13u, false, Array.Empty<PlayerDiscardState>(), Array.Empty<PlayerMeldState>(), own == 2),
                    new PlayerSeatState(3, true, 13u, false, Array.Empty<PlayerDiscardState>(), Array.Empty<PlayerMeldState>(), own == 3)
                };
                var rotOwn = new PlayerOwnState(own, "r1", new uint[] { 0, 1, 2, 3, 4, 5, 6, 7, 8, 9 }, null,
                    Array.Empty<uint>(), Array.Empty<uint>(), false, null, Array.Empty<PlayerLegalActionState>(), null, new PlayerControlState(1, false, 1));
                var rotId = new PlayerTableIdentity(1, "s1", "rm1", "r1", PlayerTableRole.Player, own, 1, 1, 1, 1, 1, 1, 1, true, $"rm1:seat:{own}");
                V3TableRenderState rotState = PlayerTableV3Mapper.Map(
                    new PlayerTableViewState(rotId, TableConnectionState.Ready, boardAfterCall, rotSeats, rotOwn, Array.Empty<PlayerClockState>(), false, Array.Empty<string>()));
                int s0 = PlayerTableV3Mapper.MapAbsoluteSeatToRelative(own, 0);
                int s1 = PlayerTableV3Mapper.MapAbsoluteSeatToRelative(own, 1);
                Assert.IsTrue(rotState.Public[s0].Groups[0].Added);
                Assert.AreEqual(34, rotState.Public[s0].Groups[0].AddedValue, "Added man5r must render at AddedValue.");
                Assert.AreEqual(4, rotState.Public[s0].Groups[0].Values[rotState.Public[s0].Groups[0].Called]);
                Assert.IsTrue(rotState.Public[s1].Groups[0].Added);
                Assert.AreEqual(4, rotState.Public[s1].Groups[0].AddedValue);
                Assert.AreEqual(34, rotState.Public[s1].Groups[0].Values[rotState.Public[s1].Groups[0].Called], "Called man5r must render at Called slot.");
            }
        }

        [Test]
        public void V3TableGraphic_25TileRiverAndLiftedSlot6_And31TileOverflow_HaveZeroOverlapOrShrink()
        {
            var canvasGo = new GameObject("V3RiverLiftCanvas", typeof(RectTransform), typeof(Canvas));
            var graphicGo = new GameObject("V3RiverLiftGraphic", typeof(RectTransform), typeof(CanvasRenderer));
            graphicGo.transform.SetParent(canvasGo.transform, false);
            var dummy = new Texture2D(1, 1);

            try
            {
                canvasGo.GetComponent<Canvas>().renderMode = RenderMode.ScreenSpaceOverlay;
                var graphic = graphicGo.AddComponent<V3TableGraphic>();
                graphic.rectTransform.sizeDelta = new Vector2(1080f, 600f);
                graphic.rectTransform.anchoredPosition = Vector2.zero;
                graphic.Perspective = true;
                graphic.InitTextureForTest(dummy);
                graphic.Model.HasBoardData = true;
                graphic.Model.Public[0].River.Clear();
                for (int r25 = 0; r25 < 25; r25++) graphic.Model.Public[0].River.Add(r25 % 34);
                graphic.Model.Hand.Clear();
                for (int h = 0; h < 10; h++) graphic.Model.Hand.Add((h + 1) % 34);
                graphic.Model.Drawn = -1;
                graphic.Model.Selected = 6;
                graphic.Model.Public[0].Groups.Add(new V3Group(new[] { 0, 0, 0 }, 1));
                Canvas.ForceUpdateCanvases();

                // Measure all 25 bottom-river face bounds directly from generated mesh.
                graphic.RenderOwnHand = false;
                using var vhRiverOnly = new VertexHelper();
                PopulateMethod.Invoke(graphic, new object[] { vhRiverOnly });
                float maxRiverFaceTableY = float.MinValue;
                int riverFaceCount = 0;
                Rect? tile25Rect = null;
                var v0 = new UIVertex();
                var v1 = new UIVertex();
                var v2 = new UIVertex();
                var v3 = new UIVertex();
                for (int i = 0; i + 3 < vhRiverOnly.currentVertCount; i += 4)
                {
                    vhRiverOnly.PopulateUIVertex(ref v0, i);
                    vhRiverOnly.PopulateUIVertex(ref v1, i + 1);
                    vhRiverOnly.PopulateUIVertex(ref v2, i + 2);
                    vhRiverOnly.PopulateUIVertex(ref v3, i + 3);
                    if (Mathf.Abs(v1.uv0.x - v0.uv0.x) <= 0.001f) continue;

                    // Bottom melds lie around Anchors[0]=(1015,566); river tiles sit in central column x in [420..660].
                    float tMinX = 540f + Mathf.Min(Mathf.Min(v0.position.x, v1.position.x), Mathf.Min(v2.position.x, v3.position.x));
                    float tMaxX = 540f + Mathf.Max(Mathf.Max(v0.position.x, v1.position.x), Mathf.Max(v2.position.x, v3.position.x));
                    float tMinY = 300f - Mathf.Max(Mathf.Max(v0.position.y, v1.position.y), Mathf.Max(v2.position.y, v3.position.y));
                    float tMaxY = 300f - Mathf.Min(Mathf.Min(v0.position.y, v1.position.y), Mathf.Min(v2.position.y, v3.position.y));
                    if (tMinX < 420f || tMaxX > 660f) continue;

                    riverFaceCount++;
                    if (tMaxY > maxRiverFaceTableY) maxRiverFaceTableY = tMaxY;
                    tile25Rect = Rect.MinMaxRect(tMinX, tMinY, tMaxX, tMaxY);
                }
                Assert.AreEqual(25, riverFaceCount, "All 25 bottom river tile faces must render.");
                Assert.IsTrue(tile25Rect.HasValue);

                // Verify lifted slot 6 outline (and gold outline border) never overlaps Row 4 river face or point (460,490).
                graphic.RenderOwnHand = true;
                Assert.IsTrue(graphic.TryGetOwnTileTableRect(6, out Rect liftedSlot6));
                Assert.Greater(liftedSlot6.yMin, maxRiverFaceTableY + 1.85f,
                    $"Lifted slot 6 top (yMin={liftedSlot6.yMin:F2}) plus gold outline must stay strictly below 5th-row river face bottom (maxY={maxRiverFaceTableY:F2}).");
                Assert.IsTrue(tile25Rect!.Value.Contains(new Vector2(460f, 490f)),
                    $"Expected 25th discard face {tile25Rect.Value} to contain (460,490).");

                Rect r = graphic.rectTransform.rect;
                Vector2 pt460_490Local = new Vector2(
                    r.xMin + 460f * r.width / V3TableGraphic.TableDesignWidth,
                    r.yMax - 490f * r.height / V3TableGraphic.TableDesignHeight);
                Vector2 pt460_490Screen = RectTransformUtility.WorldToScreenPoint(null, graphic.rectTransform.TransformPoint(pt460_490Local));
                Assert.IsFalse(graphic.TryHitTestOwnTile(pt460_490Screen, null, out _),
                    "Table point (460,490) on 5th-row discard face must NOT intersect lifted slot 6.");

                // Synthetic 31-tile overflow (row 5+): must emit all 31 faces unshrunk in 6-per-row lanes without entering OwnHand.
                graphic.Model.Public[0].River.Clear();
                for (int r31 = 0; r31 < 31; r31++) graphic.Model.Public[0].River.Add(r31 % 34);
                graphic.Model.Public[0].Groups.Clear();
                graphic.RenderOwnHand = false;
                using var vh31 = new VertexHelper();
                PopulateMethod.Invoke(graphic, new object[] { vh31 });
                int faces31 = 0;
                int rightOverflowFaces = 0;
                for (int i = 0; i + 3 < vh31.currentVertCount; i += 4)
                {
                    vh31.PopulateUIVertex(ref v0, i);
                    vh31.PopulateUIVertex(ref v1, i + 1);
                    vh31.PopulateUIVertex(ref v2, i + 2);
                    vh31.PopulateUIVertex(ref v3, i + 3);
                    if (Mathf.Abs(v1.uv0.x - v0.uv0.x) <= 0.001f) continue;
                    float tMaxY = 300f - Mathf.Min(Mathf.Min(v0.position.y, v1.position.y), Mathf.Min(v2.position.y, v3.position.y));
                    float tMinX = 540f + Mathf.Min(Mathf.Min(v0.position.x, v1.position.x), Mathf.Min(v2.position.x, v3.position.x));
                    faces31++;
                    Assert.Less(tMaxY, liftedSlot6.yMin, $"Synthetic 31-tile overflow row must not intrude into lifted own hand ({tMaxY:F2} vs {liftedSlot6.yMin:F2}).");
                    if (tMinX > 650f) rightOverflowFaces++;
                }
                Assert.AreEqual(31, faces31, "Synthetic 31-tile overflow must retain every tile unclipped.");
                Assert.AreEqual(1, rightOverflowFaces, "31st tile (6th row) must wrap into unshrunk right-side overflow lane.");
            }
            finally
            {
                UnityEngine.Object.DestroyImmediate(canvasGo);
                UnityEngine.Object.DestroyImmediate(dummy);
            }
        }
    }
}
