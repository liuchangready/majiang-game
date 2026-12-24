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
        [Test]
        public void MeldTracksRenderAboveCrossingHandReorderTracks()
        {
            var go = new GameObject("MotionOrdering", typeof(RectTransform), typeof(CanvasRenderer));
            var texture = new Texture2D(1, 1);
            try
            {
                var graphic = go.AddComponent<V3TableGraphic>(); graphic.rectTransform.sizeDelta = new Vector2(1080, 600);
                graphic.InitTextureForTest(texture);
                var p = new V3MotionPose(new V3MotionPoint(200, 400), new V3MotionPoint(240, 400),
                    new V3MotionPoint(240, 450), new V3MotionPoint(200, 450));
                var scheduler = new V3MotionScheduler();
                Assert.IsTrue(scheduler.TryAdd(new V3MotionPlan(4, 0, 1, 0, p, p, 260, face: 1, kind: V3MotionKind.Pon), 0));
                Assert.IsTrue(scheduler.TryAddCompanion(new V3MotionPlan(8, 0, 1, 0, p, p, 250, face: 2, kind: V3MotionKind.HandReorder), 0));
                const BindingFlags flags = BindingFlags.Instance | BindingFlags.NonPublic;
                typeof(V3TableGraphic).GetField("Motions", flags)!.SetValue(graphic, scheduler);
                typeof(V3TableGraphic).GetField("MotionLayer", flags)!.SetValue(graphic, true);
                typeof(V3TableGraphic).GetField("MotionNow", flags)!.SetValue(graphic, 120L);
                using var mesh = new VertexHelper(); PopulateMethod.Invoke(graphic, new object[] { mesh });
                int FindGlyph(int face)
                {
                    Rect uv = V3FaceSheet.UV(face, graphic.Model.Skin.face); var vertex = new UIVertex();
                    for (int i = 0; i < mesh.currentVertCount; i++)
                    {
                        mesh.PopulateUIVertex(ref vertex, i);
                        if (Mathf.Abs(vertex.uv0.x - uv.xMin) < .000001f && Mathf.Abs(vertex.uv0.y - uv.yMax) < .000001f) return i;
                    }
                    return -1;
                }
                int hand = FindGlyph(2), call = FindGlyph(1);
                Assert.GreaterOrEqual(hand, 0); Assert.Greater(call, hand, "The departing meld face must be drawn after the crossing hand face.");
                Assert.AreEqual(2, graphic.LastMotionTileCount);
            }
            finally { UnityEngine.Object.DestroyImmediate(go); UnityEngine.Object.DestroyImmediate(texture); }
        }

        [Test]
        public void RiichiMarkerUsesRetainedDiscardFactAndDoesNotGuessFromRiverLength()
        {
            var identity = new PlayerTableIdentity(1, "s-riichi", "r-riichi", "round-riichi", PlayerTableRole.Player, 0,
                1, 1, 1, 1, 1, 1, 1, true, "scope-riichi");
            var board = new PlayerBoardState(true, PlayerGamePhase.Discard, 0, 0, 0, 1, 0, 1, 40,
                new uint[] { 100 }, new[] { new PlayerTableScore(0, 24000) }, null, false, false, string.Empty,
                Array.Empty<PlayerTableScore>(), Array.Empty<int>(), string.Empty);
            V3TableRenderState Map(IReadOnlyList<PlayerDiscardState> river)
            {
                var seat = new PlayerSeatState(0, true, 13, true, river, Array.Empty<PlayerMeldState>(), false);
                return PlayerTableV3Mapper.Map(new PlayerTableViewState(identity, TableConnectionState.Ready, board,
                    new[] { seat }, null, Array.Empty<PlayerClockState>(), false, Array.Empty<string>()));
            }
            var pending = Map(new[] { new PlayerDiscardState(0, 1, false, false), new PlayerDiscardState(4, 2, false, false) });
            Assert.IsTrue(pending.Public[0].Riichi); Assert.AreEqual(0, pending.Public[0].Marker);
            Assert.AreEqual(1, pending.RiichiSticks); Assert.AreEqual(24000, pending.Public[0].Score);
            var recovered = Map(new[] { new PlayerDiscardState(0, 1, false, false), new PlayerDiscardState(4, 2, false, false),
                new PlayerDiscardState(8, 3, true, true) });
            Assert.AreEqual(3, recovered.Public[0].Marker); Assert.AreEqual(1, recovered.RiichiSticks);
            Assert.AreEqual(24000, recovered.Public[0].Score);
        }

        [Test]
        public void ConfirmedDoraFlipKeepsOldIndicatorAndDelaysNewSweep()
        {
            var go = new GameObject("DoraFlip", typeof(RectTransform), typeof(CanvasRenderer));
            var texture = new Texture2D(1, 1);
            try
            {
                var table = go.AddComponent<V3TableGraphic>(); table.rectTransform.sizeDelta = new Vector2(1080, 600);
                table.InitTextureForTest(texture); table.Model.HasBoardData = true;
                table.Model.DoraIndicators.Add(3); table.Model.DoraIndicators.Add(5); table.Model.DoraIndicators.Add(7);
                const BindingFlags flags = BindingFlags.Instance | BindingFlags.NonPublic;
                typeof(V3TableGraphic).GetField("DoraFlipIndex", flags)!.SetValue(table, 1);
                typeof(V3TableGraphic).GetField("DoraFlipStart", flags)!.SetValue(table, 100L);
                typeof(V3TableGraphic).GetField("DoraFlipNow", flags)!.SetValue(table, 120L);
                using (var mesh = new VertexHelper())
                {
                    PopulateMethod.Invoke(table, new object[] { mesh });
                    Assert.AreEqual(1, ExtractGlyphQuads(mesh, 3, table.Model.Skin.face).Count);
                    Assert.AreEqual(0, ExtractGlyphQuads(mesh, 5, table.Model.Skin.face).Count);
                    Assert.AreEqual(0, ExtractGlyphQuads(mesh, 7, table.Model.Skin.face).Count);
                }
                var shiny = typeof(V3TableGraphic).GetMethod("IsShinyTile", flags)!;
                Assert.IsTrue((bool)shiny.Invoke(table, new object[] { 4 })!);
                Assert.IsFalse((bool)shiny.Invoke(table, new object[] { 6 })!);
                Assert.IsFalse((bool)shiny.Invoke(table, new object[] { 8 })!);
                typeof(V3TableGraphic).GetField("DoraFlipNow", flags)!.SetValue(table, 220L);
                using (var mesh = new VertexHelper())
                {
                    PopulateMethod.Invoke(table, new object[] { mesh });
                    Assert.AreEqual(1, ExtractGlyphQuads(mesh, 3, table.Model.Skin.face).Count);
                    Assert.AreEqual(1, ExtractGlyphQuads(mesh, 5, table.Model.Skin.face).Count);
                    Assert.AreEqual(0, ExtractGlyphQuads(mesh, 7, table.Model.Skin.face).Count);
                }
                Assert.IsTrue((bool)shiny.Invoke(table, new object[] { 4 })!);
                Assert.IsTrue((bool)shiny.Invoke(table, new object[] { 6 })!);
                Assert.IsFalse((bool)shiny.Invoke(table, new object[] { 8 })!);
                typeof(V3TableGraphic).GetField("DoraFlipIndex", flags)!.SetValue(table, 2);
                typeof(V3TableGraphic).GetField("DoraFlipStart", flags)!.SetValue(table, 260L);
                typeof(V3TableGraphic).GetField("DoraFlipNow", flags)!.SetValue(table, 380L);
                using (var mesh = new VertexHelper())
                {
                    PopulateMethod.Invoke(table, new object[] { mesh });
                    Assert.AreEqual(1, ExtractGlyphQuads(mesh, 5, table.Model.Skin.face).Count);
                    Assert.AreEqual(1, ExtractGlyphQuads(mesh, 7, table.Model.Skin.face).Count);
                }
                Assert.IsTrue((bool)shiny.Invoke(table, new object[] { 8 })!);
            }
            finally { UnityEngine.Object.DestroyImmediate(go); UnityEngine.Object.DestroyImmediate(texture); }
        }

        [TestCase(0, false)] [TestCase(1, false)] [TestCase(2, false)] [TestCase(3, false)]
        [TestCase(0, true)] [TestCase(1, true)] [TestCase(2, true)] [TestCase(3, true)]
        public void AddedKanMotionRetainsBasePonAndLandsOnStaticRedFive(int seat, bool perspective)
        {
            var sg = new GameObject("AddedStatic", typeof(RectTransform), typeof(CanvasRenderer));
            var mg = new GameObject("AddedMoving", typeof(RectTransform), typeof(CanvasRenderer));
            var texture = new Texture2D(1, 1);
            try
            {
                var table = sg.AddComponent<V3TableGraphic>(); var moving = mg.AddComponent<V3TableGraphic>();
                table.rectTransform.sizeDelta = moving.rectTransform.sizeDelta = new Vector2(1080, 600);
                table.InitTextureForTest(texture); moving.InitTextureForTest(texture); table.Perspective = perspective;
                table.Model.Public[seat].Groups.Add(new V3Group(new[] { 1, 2, 3 }, 1, true, 34));
                Assert.IsTrue(table.TryAddedKanFace(seat, 0, out var end));
                using var finalMesh = new VertexHelper(); PopulateMethod.Invoke(table, new object[] { finalMesh });
                var finalGlyph = ExtractGlyphQuads(finalMesh, 34, table.Model.Skin.face); Assert.AreEqual(1, finalGlyph.Count);
                V3MotionPoint Move(V3MotionPoint p) => new V3MotionPoint(p.X + 30f, p.Y - 20f);
                var start = new V3MotionPose(Move(end.A), Move(end.B), Move(end.C), Move(end.D),
                    Move(end.TopA), Move(end.TopB), Move(end.BottomC), Move(end.BottomD), Move(end.DepthA), Move(end.DepthB));
                var scheduler = new V3MotionScheduler();
                Assert.IsTrue(scheduler.TryAdd(new V3MotionPlan(19, seat, 1, 0, start, end, 180, face: 34,
                    kind: V3MotionKind.Kan, meldGroup: 0, meldSlot: 3, endSideways: true), 0));
                const BindingFlags flags = BindingFlags.Instance | BindingFlags.NonPublic;
                typeof(V3TableGraphic).GetField("Motions", flags)!.SetValue(table, scheduler);
                typeof(V3TableGraphic).GetField("Motions", flags)!.SetValue(moving, scheduler);
                typeof(V3TableGraphic).GetField("MotionLayer", flags)!.SetValue(moving, true);
                typeof(V3TableGraphic).GetField("MotionNow", flags)!.SetValue(moving, 179L); moving.Model = table.Model;
                using var stationary = new VertexHelper(); using var flight = new VertexHelper();
                PopulateMethod.Invoke(table, new object[] { stationary }); PopulateMethod.Invoke(moving, new object[] { flight });
                Assert.AreEqual(1, ExtractGlyphQuads(stationary, 2, table.Model.Skin.face).Count, "The original called tile must remain.");
                Assert.AreEqual(0, ExtractGlyphQuads(stationary, 34, table.Model.Skin.face).Count);
                var animated = ExtractGlyphQuads(flight, 34, table.Model.Skin.face); Assert.AreEqual(1, animated.Count);
                for (int i = 0; i < 4; i++) Assert.LessOrEqual(Vector2.Distance(animated[0][i].position, finalGlyph[0][i].position), 1f);
            }
            finally { UnityEngine.Object.DestroyImmediate(sg); UnityEngine.Object.DestroyImmediate(mg); UnityEngine.Object.DestroyImmediate(texture); }
        }

        [TestCase(0, false)] [TestCase(1, false)] [TestCase(2, false)] [TestCase(3, false)]
        [TestCase(0, true)] [TestCase(1, true)] [TestCase(2, true)] [TestCase(3, true)]
        public void SidewaysDiscardFlightHandsOffToActualStaticGlyph(int seat, bool perspective)
        {
            var sg = new GameObject("RiichiStatic", typeof(RectTransform), typeof(CanvasRenderer));
            var mg = new GameObject("RiichiMoving", typeof(RectTransform), typeof(CanvasRenderer));
            var texture = new Texture2D(1, 1);
            try
            {
                var table = sg.AddComponent<V3TableGraphic>(); var moving = mg.AddComponent<V3TableGraphic>();
                table.rectTransform.sizeDelta = moving.rectTransform.sizeDelta = new Vector2(1080, 600);
                table.InitTextureForTest(texture); moving.InitTextureForTest(texture); table.Perspective = perspective;
                for (int i = 0; i < 7; i++) table.Model.Public[seat].River.Add(i == 6 ? 3 : 0);
                table.Model.Public[seat].Marker = 7;
                Assert.IsTrue(table.TryRiverFace(seat, 6, out var end));
                using var finalMesh = new VertexHelper(); PopulateMethod.Invoke(table, new object[] { finalMesh });
                var finalGlyph = ExtractGlyphQuads(finalMesh, 3, table.Model.Skin.face);
                Assert.AreEqual(1, finalGlyph.Count);
                V3MotionPoint Move(V3MotionPoint p) => new V3MotionPoint(p.X + 30f, p.Y - 20f);
                var start = new V3MotionPose(Move(end.A), Move(end.B), Move(end.C), Move(end.D),
                    Move(end.TopA), Move(end.TopB), Move(end.BottomC), Move(end.BottomD), Move(end.DepthA), Move(end.DepthB));
                var scheduler = new V3MotionScheduler();
                Assert.IsTrue(scheduler.TryAdd(new V3MotionPlan(12, seat, 1, 0, start, end, 180, 6, 3, endSideways: true), 0));
                const BindingFlags flags = BindingFlags.Instance | BindingFlags.NonPublic;
                typeof(V3TableGraphic).GetField("Motions", flags)!.SetValue(table, scheduler);
                typeof(V3TableGraphic).GetField("Motions", flags)!.SetValue(moving, scheduler);
                typeof(V3TableGraphic).GetField("MotionLayer", flags)!.SetValue(moving, true);
                typeof(V3TableGraphic).GetField("MotionNow", flags)!.SetValue(moving, 179L); moving.Model = table.Model;
                using var stationary = new VertexHelper(); using var flight = new VertexHelper();
                PopulateMethod.Invoke(table, new object[] { stationary }); PopulateMethod.Invoke(moving, new object[] { flight });
                Assert.AreEqual(0, ExtractGlyphQuads(stationary, 3, table.Model.Skin.face).Count);
                var animated = ExtractGlyphQuads(flight, 3, table.Model.Skin.face);
                Assert.AreEqual(1, animated.Count);
                for (int i = 0; i < 4; i++) Assert.LessOrEqual(Vector2.Distance(animated[0][i].position, finalGlyph[0][i].position), 1f);
            }
            finally { UnityEngine.Object.DestroyImmediate(sg); UnityEngine.Object.DestroyImmediate(mg); UnityEngine.Object.DestroyImmediate(texture); }
        }

        [TestCase(0, false)] [TestCase(1, false)] [TestCase(2, false)] [TestCase(3, false)]
        [TestCase(0, true)] [TestCase(1, true)] [TestCase(2, true)] [TestCase(3, true)]
        public void MeldMotionEndpointsMatchStaticGlyphs(int seat, bool perspective)
        {
            var go = new GameObject("MeldPose", typeof(RectTransform), typeof(CanvasRenderer));
            var texture = new Texture2D(1, 1);
            try
            {
                var table = go.AddComponent<V3TableGraphic>();
                table.rectTransform.sizeDelta = new Vector2(1080, 600);
                table.InitTextureForTest(texture); table.Perspective = perspective;
                table.Model.Skin.scales[seat + 8] = seat % 2 == 0 ? .6f : 1.5f;
                table.Model.Public[seat].Groups.Add(new V3Group(new[] { 1, 2, 3 }, 1));
                using var mesh = new VertexHelper(); PopulateMethod.Invoke(table, new object[] { mesh });
                for (int slot = 0; slot < 3; slot++)
                {
                    Assert.IsTrue(table.TryMeldFace(seat, 0, slot, out var pose));
                    var quads = ExtractGlyphQuads(mesh, slot + 1, table.Model.Skin.face);
                    Assert.AreEqual(1, quads.Count);
                    var center = new Vector2((pose.A.X + pose.B.X + pose.C.X + pose.D.X) / 4f,
                        (pose.A.Y + pose.B.Y + pose.C.Y + pose.D.Y) / 4f);
                    var corners = slot == 1 ? new[] { pose.D, pose.A, pose.B, pose.C } : new[] { pose.A, pose.B, pose.C, pose.D };
                    for (int i = 0; i < 4; i++)
                    {
                        Vector2 p = Vector2.Lerp(center, new Vector2(corners[i].X, corners[i].Y), .89f);
                        var expected = new Vector2(table.rectTransform.rect.xMin + p.x, table.rectTransform.rect.yMax - p.y);
                        Assert.LessOrEqual(Vector2.Distance(expected, quads[0][i].position), 1f);
                    }
                }
            }
            finally { UnityEngine.Object.DestroyImmediate(go); UnityEngine.Object.DestroyImmediate(texture); }
        }

        [Test]
        public void PresenterInvalidatesChangedSeatEvenWhenAnotherSeatHasAnEvent()
        {
            var root = new GameObject("SplitHintPresenter");
            try
            {
                var presenter = root.AddComponent<TablePresenter>();
                const BindingFlags flags = BindingFlags.Instance | BindingFlags.NonPublic;
                var hints = (bool?[])typeof(TablePresenter).GetField("_publicSeatSplitDrawHints", flags)!.GetValue(presenter)!;
                hints[1] = true;
                var board = new PlayerBoardState(true, PlayerGamePhase.Discard, 0, 0, 0, 0, 0, 1, 50,
                    new uint[] { 0 }, Array.Empty<PlayerTableScore>(), null, false, false, string.Empty,
                    Array.Empty<PlayerTableScore>(), Array.Empty<int>(), string.Empty);
                var identity = new PlayerTableIdentity(1, "s1", "rm1", "r1", PlayerTableRole.Player, 0,
                    1, 1, 1, 1, 1, 1, 1, true, "rm1:seat:0");
                PlayerTableViewState View(uint count) => new PlayerTableViewState(identity, TableConnectionState.Ready, board,
                    new[] { new PlayerSeatState(1, true, count, false, Array.Empty<PlayerDiscardState>(),
                        Array.Empty<PlayerMeldState>(), false) }, null, Array.Empty<PlayerClockState>(), false, Array.Empty<string>());
                var events = new[] { new ConfirmedVisibleEvent(2, 0, ConfirmedVisibleEventKind.TileDrawn,
                    ConfirmedEventVisibility.Public, -1, 2, null) };
                var constructor = typeof(ClientVisibleEventMapping).GetConstructors(flags)[0];
                var mapping = (ClientVisibleEventMapping)constructor.Invoke(new object?[] { true, "ACCEPTED", false, false,
                    null, events, Array.Empty<ClientVisibleStateOnlyEvent>() });
                typeof(TablePresenter).GetMethod("UpdatePublicSeatSplitDrawHints", flags)!.Invoke(presenter,
                    new object?[] { false, View(11), View(10), mapping });
                Assert.IsNull(hints[1], "An unrelated event must not preserve a changed seat's stale draw hint.");
                Assert.IsTrue(hints[2], "The confirmed draw still updates its own seat.");
            }
            finally { UnityEngine.Object.DestroyImmediate(root); }
        }

        [TestCase(1, false)] [TestCase(2, false)] [TestCase(3, false)]
        [TestCase(1, true)] [TestCase(2, true)] [TestCase(3, true)]
        public void PublicDrawUsesTheCompleteStaticAnonymousMeshAtHandoff(int seat, bool perspective)
        {
            var sg = new GameObject("StaticBack", typeof(RectTransform), typeof(CanvasRenderer));
            var mg = new GameObject("MovingBack", typeof(RectTransform), typeof(CanvasRenderer));
            var texture = new Texture2D(1, 1);
            try
            {
                var table = sg.AddComponent<V3TableGraphic>(); var moving = mg.AddComponent<V3TableGraphic>();
                table.rectTransform.sizeDelta = moving.rectTransform.sizeDelta = new Vector2(1080, 600);
                table.Perspective = moving.Perspective = perspective;
                table.InitTextureForTest(texture); moving.InitTextureForTest(texture);
                table.Model.Public[seat].Count = 1; table.Model.Public[seat].SplitDraw = true;
                moving.Model = table.Model;
                Assert.IsTrue(table.TryOpponentDrawFace(seat, out V3MotionPose end));
                V3MotionPoint Shift(V3MotionPoint p) => new V3MotionPoint(p.X + 18, p.Y - 18);
                var start = new V3MotionPose(Shift(end.A), Shift(end.B), Shift(end.C), Shift(end.D),
                    Shift(end.TopA), Shift(end.TopB), Shift(end.BottomC), Shift(end.BottomD), Shift(end.DepthA), Shift(end.DepthB));
                var draw = new V3PublicDrawMotion(seat, start, end, 0, 120);
                const BindingFlags flags = BindingFlags.Instance | BindingFlags.NonPublic;
                typeof(V3TableGraphic).GetField("MotionLayer", flags)!.SetValue(moving, true);
                typeof(V3TableGraphic).GetField("PublicDraw", flags)!.SetValue(moving, draw);
                typeof(V3TableGraphic).GetField("MotionNow", flags)!.SetValue(moving, 119L);
                using var full = new VertexHelper(); using var hidden = new VertexHelper(); using var flight = new VertexHelper();
                PopulateMethod.Invoke(table, new object[] { full });
                typeof(V3TableGraphic).GetField("PublicDraw", flags)!.SetValue(table, draw);
                PopulateMethod.Invoke(table, new object[] { hidden }); PopulateMethod.Invoke(moving, new object[] { flight });
                Assert.Greater(flight.currentVertCount, 30, "Cap, sides, motif and shadow must use the complete mesh.");
                Assert.AreEqual(1, moving.LastMotionTileCount);
                Assert.AreEqual(flight.currentVertCount, full.currentVertCount - hidden.currentVertCount);
                var x = new UIVertex(); var y = new UIVertex(); bool matched = false;
                for (int startIndex = 0; startIndex + flight.currentVertCount <= full.currentVertCount && !matched; startIndex++)
                {
                    matched = true;
                    for (int i = 0; i < flight.currentVertCount; i++)
                    {
                        full.PopulateUIVertex(ref x, startIndex + i); flight.PopulateUIVertex(ref y, i);
                        if (Vector2.Distance(x.position, y.position) > 1f || !x.color.Equals(y.color) || x.uv0 != y.uv0)
                        { matched = false; break; }
                    }
                }
                Assert.IsTrue(matched, "Every dynamic vertex, including edges and shadow, must match the static handoff.");
            }
            finally { UnityEngine.Object.DestroyImmediate(sg); UnityEngine.Object.DestroyImmediate(mg); UnityEngine.Object.DestroyImmediate(texture); }
        }

        [Test]
        public void MarkedDrawUsesMovingOutlineForRealHitTests()
        {
            var go = new GameObject("MovingHit", typeof(RectTransform), typeof(CanvasRenderer));
            try
            {
                var graphic = go.AddComponent<V3TableGraphic>(); graphic.rectTransform.sizeDelta = new Vector2(1080, 600);
                graphic.Model.Hand.Add(1); graphic.Model.Drawn = 3; graphic.Model.DrawnMarked = true;
                Assert.IsTrue(graphic.TryOwnDrawFace(out V3MotionPose end));
                V3MotionPoint Shift(V3MotionPoint p) => new V3MotionPoint(p.X + 20, p.Y - 20);
                var start = new V3MotionPose(Shift(end.A), Shift(end.B), Shift(end.C), Shift(end.D),
                    Shift(end.TopA), Shift(end.TopB), Shift(end.BottomC), Shift(end.BottomD), Shift(end.DepthA), Shift(end.DepthB));
                var scheduler = new V3MotionScheduler();
                Assert.IsTrue(scheduler.TryAdd(new V3MotionPlan(12, 0, 1, 0, start, end, 140, 1, 3, true, V3MotionKind.Draw, true), 0));
                const BindingFlags flags = BindingFlags.Instance | BindingFlags.NonPublic;
                typeof(V3TableGraphic).GetField("Motions", flags)!.SetValue(graphic, scheduler);
                typeof(V3TableGraphic).GetField("MotionNow", flags)!.SetValue(graphic, 70L);
                Assert.IsTrue(graphic.TryGetOwnTileTableRect(1, out Rect rect));
                Rect r = graphic.rectTransform.rect;
                Vector2 Screen(Vector2 p) => RectTransformUtility.WorldToScreenPoint(null, graphic.rectTransform.TransformPoint(
                    new Vector2(r.xMin + p.x * r.width / 1080f, r.yMax - p.y * r.height / 600f)));
                Assert.IsTrue(graphic.IsPointInsideOwnTileScreenPoint(1, Screen(new Vector2(rect.xMax - 2, rect.yMin + 10)), null));
                Assert.IsFalse(graphic.IsPointInsideOwnTileScreenPoint(1, Screen(new Vector2(rect.xMin + 15, rect.yMax + 5)), null));
            }
            finally { UnityEngine.Object.DestroyImmediate(go); }
        }
        [TestCase(1)] [TestCase(2)] [TestCase(3)]
        public void OpponentDrawOriginRequiresAVisibleSplitSlot(int seat)
        {
            var go = new GameObject("OpponentDrawOrigin", typeof(RectTransform), typeof(CanvasRenderer));
            try
            {
                var graphic = go.AddComponent<V3TableGraphic>();
                graphic.Model.Public[seat].Count = 14;
                Assert.IsFalse(graphic.TryOpponentDrawFace(seat, out _));
                graphic.Model.Public[seat].SplitDraw = true;
                Assert.IsTrue(graphic.TryOpponentDrawFace(seat, out V3MotionPose pose));
                Assert.Greater(Vector2.Distance(new Vector2(pose.A.X, pose.A.Y), new Vector2(pose.C.X, pose.C.Y)), 1f);
            }
            finally { UnityEngine.Object.DestroyImmediate(go); }
        }

        [TestCase(1, false, .6f, 7)] [TestCase(2, false, 1.5f, 13)] [TestCase(3, false, .6f, 19)]
        [TestCase(1, true, 1.5f, 24)] [TestCase(2, true, .6f, 7)] [TestCase(3, true, 1.5f, 13)]
        public void OpponentDiscardMeshHasOneOwnerAndLandsAtTheStaticSlot(int seat, bool perspective, float scale, int count)
        {
            var sGo = new GameObject("OpponentStatic", typeof(RectTransform), typeof(CanvasRenderer));
            var mGo = new GameObject("OpponentMoving", typeof(RectTransform), typeof(CanvasRenderer));
            var texture = new Texture2D(1, 1);
            try
            {
                var table = sGo.AddComponent<V3TableGraphic>(); var moving = mGo.AddComponent<V3TableGraphic>();
                table.rectTransform.sizeDelta = moving.rectTransform.sizeDelta = new Vector2(1080, 600);
                table.InitTextureForTest(texture); moving.InitTextureForTest(texture); table.Perspective = perspective;
                table.Model.Skin.scales[seat + 4] = scale;
                for (int i = 0; i < count; i++) table.Model.Public[seat].River.Add(i == count - 1 ? 3 : 0);
                Assert.IsTrue(table.TryRiverFace(seat, count - 1, out V3MotionPose end));
                using var finalMesh = new VertexHelper(); PopulateMethod.Invoke(table, new object[] { finalMesh });
                var finalGlyph = ExtractGlyphQuads(finalMesh, 3, table.Model.Skin.face);
                Assert.AreEqual(1, finalGlyph.Count);
                V3MotionPoint Shift(V3MotionPoint p) => new V3MotionPoint(p.X + 40f, p.Y - 30f);
                var start = new V3MotionPose(Shift(end.A), Shift(end.B), Shift(end.C), Shift(end.D),
                    Shift(end.TopA), Shift(end.TopB), Shift(end.BottomC), Shift(end.BottomD), Shift(end.DepthA), Shift(end.DepthB));
                var scheduler = new V3MotionScheduler();
                Assert.IsTrue(scheduler.TryAdd(new V3MotionPlan(12, seat, 1, 0, start, end, 180, count - 1, 3), 0));
                const BindingFlags flags = BindingFlags.Instance | BindingFlags.NonPublic;
                typeof(V3TableGraphic).GetField("Motions", flags)!.SetValue(table, scheduler);
                typeof(V3TableGraphic).GetField("Motions", flags)!.SetValue(moving, scheduler);
                typeof(V3TableGraphic).GetField("MotionLayer", flags)!.SetValue(moving, true); moving.Model = table.Model;
                foreach (long time in new long[] { 0, 90, 179, 180 })
                {
                    scheduler.Advance(time); typeof(V3TableGraphic).GetField("MotionNow", flags)!.SetValue(moving, time);
                    using var s = new VertexHelper(); using var m = new VertexHelper();
                    PopulateMethod.Invoke(table, new object[] { s }); PopulateMethod.Invoke(moving, new object[] { m });
                    var still = ExtractGlyphQuads(s, 3, table.Model.Skin.face);
                    var flight = ExtractGlyphQuads(m, 3, table.Model.Skin.face);
                    Assert.AreEqual(time < 180 ? 0 : 1, still.Count);
                    Assert.AreEqual(time < 180 ? 1 : 0, flight.Count);
                    if (time == 179)
                        for (int i = 0; i < 4; i++) Assert.LessOrEqual(Vector2.Distance(flight[0][i].position, finalGlyph[0][i].position), 1f);
                }
            }
            finally { UnityEngine.Object.DestroyImmediate(sGo); UnityEngine.Object.DestroyImmediate(mGo); UnityEngine.Object.DestroyImmediate(texture); }
        }
        [Test]
        public void SelectionSamplingUsesTheSameIntermediateOutlineForDrawingAndHitTesting()
        {
            var go = new GameObject("SelectionGeometry", typeof(RectTransform), typeof(CanvasRenderer));
            var texture = new Texture2D(1, 1);
            try
            {
                var graphic = go.AddComponent<V3TableGraphic>();
                graphic.rectTransform.sizeDelta = new Vector2(1080, 600);
                graphic.InitTextureForTest(texture);
                graphic.Model.Hand.Add(3); graphic.Model.Selected = 0;
                var selection = new V3SelectionMotion(); selection.Retarget(0, 25, 1000, 90);
                const BindingFlags flags = BindingFlags.Instance | BindingFlags.NonPublic;
                typeof(V3TableGraphic).GetField("SelectionMotion", flags)!.SetValue(graphic, selection);
                typeof(V3TableGraphic).GetField("SelectionNow", flags)!.SetValue(graphic, 1045L);
                Assert.IsTrue(graphic.TryGetOwnTileTableRect(0, out Rect middle));
                Assert.AreEqual(V3TableGraphic.OwnHandBaseY - 12.5f, middle.yMin, .01f);
                using var mesh = new VertexHelper(); PopulateMethod.Invoke(graphic, new object[] { mesh });
                Assert.AreEqual(1, ExtractGlyphQuads(mesh, 3, graphic.Model.Skin.face).Count);
                selection.Retarget(-1, 25, 1045, 90);
                Assert.IsTrue(graphic.TryGetOwnTileTableRect(0, out Rect unchanged));
                Assert.AreEqual(middle.yMin, unchanged.yMin, .001f);
                typeof(V3TableGraphic).GetField("SelectionNow", flags)!.SetValue(graphic, 1135L);
                Assert.IsTrue(graphic.TryGetOwnTileTableRect(0, out Rect returned));
                Assert.AreEqual(V3TableGraphic.OwnHandBaseY, returned.yMin, .01f);
            }
            finally { UnityEngine.Object.DestroyImmediate(go); UnityEngine.Object.DestroyImmediate(texture); }
        }
        private static System.Collections.IEnumerable RiverPoseCases()
        {
            for (int seat = 0; seat < 4; seat++)
                foreach (bool perspective in new[] { false, true })
                    foreach (int count in new[] { 6, 7, 12, 13, 18, 19, 24 })
                        foreach (float scale in new[] { .6f, 1.5f })
                            yield return new TestCaseData(seat, perspective, count, scale);
        }

        [TestCaseSource(nameof(RiverPoseCases))]
        public void RiverPoseUsesTheSameProjectedSlotAsStaticMesh(int seat, bool perspective, int count, float scale)
        {
            var go = new GameObject("RiverPose", typeof(RectTransform), typeof(CanvasRenderer));
            var texture = new Texture2D(1, 1);
            try
            {
                var table = go.AddComponent<V3TableGraphic>();
                table.rectTransform.sizeDelta = new Vector2(1080, 600);
                table.InitTextureForTest(texture); table.Perspective = perspective;
                table.Model.Skin.scales[seat + 4] = scale;
                for (int i = 0; i < count; i++) table.Model.Public[seat].River.Add(i == count - 1 ? 3 : 0);
                Assert.IsTrue(table.TryRiverFace(seat, count - 1, out var pose));
                using var mesh = new VertexHelper(); PopulateMethod.Invoke(table, new object[] { mesh });
                var quads = ExtractGlyphQuads(mesh, 3, table.Model.Skin.face);
                Assert.AreEqual(1, quads.Count);
                var center = new Vector2((pose.A.X + pose.B.X + pose.C.X + pose.D.X) / 4f,
                    (pose.A.Y + pose.B.Y + pose.C.Y + pose.D.Y) / 4f);
                var corners = new[] { pose.A, pose.B, pose.C, pose.D };
                for (int i = 0; i < 4; i++)
                {
                    Vector2 p = Vector2.Lerp(center, new Vector2(corners[i].X, corners[i].Y), .89f);
                    var expected = new Vector2(table.rectTransform.rect.xMin + p.x, table.rectTransform.rect.yMax - p.y);
                    Assert.LessOrEqual(Vector2.Distance(expected, quads[0][i].position), 1f);
                }
            }
            finally { UnityEngine.Object.DestroyImmediate(go); UnityEngine.Object.DestroyImmediate(texture); }
        }
        [Test]
        public void HandReorderOwnsItsEntityUntilHandoff()
        {
            var staticGo = new GameObject("HandStatic", typeof(RectTransform), typeof(CanvasRenderer));
            var dynamicGo = new GameObject("HandMoving", typeof(RectTransform), typeof(CanvasRenderer));
            var texture = new Texture2D(1, 1);
            try
            {
                var table = staticGo.AddComponent<V3TableGraphic>();
                var moving = dynamicGo.AddComponent<V3TableGraphic>();
                table.rectTransform.sizeDelta = moving.rectTransform.sizeDelta = new Vector2(1080, 600);
                table.InitTextureForTest(texture); moving.InitTextureForTest(texture);
                table.Model.Hand.Add(0); table.Model.Hand.Add(3); table.Model.Hand.Add(0);
                Assert.IsTrue(table.TryOwnSlotFace(0, out var start));
                Assert.IsTrue(table.TryOwnSlotFace(1, out var end));
                table.Model.Public[0].River.Add(2);
                Assert.IsTrue(table.TryOwnRiverFace(0, out var river));
                var scheduler = new V3MotionScheduler();
                Assert.IsTrue(scheduler.TryAdd(new V3MotionPlan(8, 0, 1, 0, start, river, face: 2), 0));
                Assert.IsTrue(scheduler.TryAddCompanion(new V3MotionPlan(12, 0, 1, 0, start, end, 250, 1, 3,
                    kind: V3MotionKind.HandReorder), 0));
                const BindingFlags flags = BindingFlags.Instance | BindingFlags.NonPublic;
                typeof(V3TableGraphic).GetField("Motions", flags)!.SetValue(table, scheduler);
                typeof(V3TableGraphic).GetField("Motions", flags)!.SetValue(moving, scheduler);
                typeof(V3TableGraphic).GetField("MotionLayer", flags)!.SetValue(moving, true);
                moving.Model = table.Model;
                foreach (long time in new long[] { 0, 80, 165, 249, 250 })
                {
                    scheduler.Advance(time);
                    typeof(V3TableGraphic).GetField("MotionNow", flags)!.SetValue(moving, time);
                    using var s = new VertexHelper(); using var m = new VertexHelper();
                    PopulateMethod.Invoke(table, new object[] { s }); PopulateMethod.Invoke(moving, new object[] { m });
                    Assert.AreEqual(time < 250 ? 0 : 1, ExtractGlyphQuads(s, 3, table.Model.Skin.face).Count);
                    Assert.AreEqual(time < 250 ? 1 : 0, ExtractGlyphQuads(m, 3, table.Model.Skin.face).Count);
                }
            }
            finally { UnityEngine.Object.DestroyImmediate(staticGo); UnityEngine.Object.DestroyImmediate(dynamicGo); UnityEngine.Object.DestroyImmediate(texture); }
        }
        private static List<UIVertex[]> ExtractGlyphQuads(VertexHelper mesh, int face, int style)
        {
            Rect uv = V3FaceSheet.UV(face, style); var found = new List<UIVertex[]>(); var vertex = new UIVertex();
            for (int i = 0; i + 3 < mesh.currentVertCount; i++)
            {
                mesh.PopulateUIVertex(ref vertex, i);
                if (Mathf.Abs(vertex.uv0.x - uv.xMin) > .000001f || Mathf.Abs(vertex.uv0.y - uv.yMax) > .000001f) continue;
                var quad = new UIVertex[4];
                for (int j = 0; j < 4; j++) mesh.PopulateUIVertex(ref quad[j], i + j);
                found.Add(quad); i += 3;
            }
            return found;
        }

        private static List<UIVertex[]> MeshQuads(VertexHelper mesh)
        {
            var result = new List<UIVertex[]>();
            for (int i = 0; i + 3 < mesh.currentVertCount; i += 4)
            {
                var quad = new UIVertex[4];
                for (int j = 0; j < 4; j++) mesh.PopulateUIVertex(ref quad[j], i + j);
                result.Add(quad);
            }
            return result;
        }

        private static bool SameQuad(UIVertex[] a, UIVertex[] b, float tolerance = 1f, int colorTolerance = 2)
        {
            for (int i = 0; i < 4; i++)
            {
                if (Vector2.Distance(a[i].position, b[i].position) > tolerance ||
                    Vector2.Distance(a[i].uv0, b[i].uv0) > .00001f ||
                    Vector2.Distance(a[i].uv1, b[i].uv1) > .00001f ||
                    Vector2.Distance(a[i].uv2, b[i].uv2) > .00001f ||
                    Math.Abs(a[i].color.r - b[i].color.r) > colorTolerance || Math.Abs(a[i].color.g - b[i].color.g) > colorTolerance ||
                    Math.Abs(a[i].color.b - b[i].color.b) > colorTolerance || Math.Abs(a[i].color.a - b[i].color.a) > colorTolerance) return false;
            }
            return true;
        }

        private static List<UIVertex[]> MeshDifference(VertexHelper withTile, VertexHelper withoutTile)
        {
            var rest = MeshQuads(withoutTile); var difference = new List<UIVertex[]>();
            foreach (var quad in MeshQuads(withTile))
            {
                int index = rest.FindIndex(candidate => SameQuad(quad, candidate, .001f, 0));
                if (index >= 0) rest.RemoveAt(index); else difference.Add(quad);
            }
            return difference;
        }

        [Test]
        public void ConcurrentSameFaceTracksOccupyDifferentSlotsAcrossTheRowBoundary()
        {
            var staticGo = new GameObject("StaticConcurrent", typeof(RectTransform), typeof(CanvasRenderer));
            var dynamicGo = new GameObject("DynamicConcurrent", typeof(RectTransform), typeof(CanvasRenderer));
            var texture = new Texture2D(1, 1);
            try
            {
                var table = staticGo.AddComponent<V3TableGraphic>(); var moving = dynamicGo.AddComponent<V3TableGraphic>();
                table.rectTransform.sizeDelta = moving.rectTransform.sizeDelta = new Vector2(1080, 600);
                table.InitTextureForTest(texture); moving.InitTextureForTest(texture);
                for (int i = 0; i < 7; i++) table.Model.Public[0].River.Add(i >= 5 ? 3 : 0);
                Assert.IsTrue(table.TryOwnRiverFace(5, out var endA)); Assert.IsTrue(table.TryOwnRiverFace(6, out var endB));
                table.Model.Hand.Add(0); table.Model.Drawn = 3;
                Assert.IsTrue(table.TryOwnDrawFace(out var startA));
                table.Model.Hand.Add(0); Assert.IsTrue(table.TryOwnDrawFace(out var startB)); table.Model.Drawn = -1;
                var scheduler = new V3MotionScheduler();
                Assert.IsTrue(scheduler.TryAdd(new V3MotionPlan(12, 0, 1, 0, startA, endA, 100, 5, 3), 0));
                Assert.IsTrue(scheduler.TryAdd(new V3MotionPlan(13, 0, 1, 1, startB, endB, 200, 6, 3), 0));
                const BindingFlags flags = BindingFlags.Instance | BindingFlags.NonPublic;
                typeof(V3TableGraphic).GetField("Motions", flags)!.SetValue(table, scheduler);
                typeof(V3TableGraphic).GetField("Motions", flags)!.SetValue(moving, scheduler);
                typeof(V3TableGraphic).GetField("MotionLayer", flags)!.SetValue(moving, true); moving.Model = table.Model;
                Vector2[] Expected(V3MotionPose p)
                {
                    var center = new Vector2((p.A.X + p.B.X + p.C.X + p.D.X) / 4f, (p.A.Y + p.B.Y + p.C.Y + p.D.Y) / 4f);
                    var points = new[] { p.A, p.B, p.C, p.D }; var result = new Vector2[4];
                    for (int i = 0; i < 4; i++) { var point = Vector2.Lerp(center, new Vector2(points[i].X, points[i].Y), .89f); result[i] = new Vector2(table.rectTransform.rect.xMin + point.x, table.rectTransform.rect.yMax - point.y); }
                    return result;
                }
                foreach (long time in new long[] { 0, 50, 100, 200 })
                {
                    scheduler.Advance(time); typeof(V3TableGraphic).GetField("MotionNow", flags)!.SetValue(moving, time);
                    using var s = new VertexHelper(); using var m = new VertexHelper();
                    PopulateMethod.Invoke(table, new object[] { s }); PopulateMethod.Invoke(moving, new object[] { m });
                    var staticQuads = ExtractGlyphQuads(s, 3, table.Model.Skin.face); var dynamicQuads = ExtractGlyphQuads(m, 3, table.Model.Skin.face);
                    Assert.AreEqual(time < 100 ? 0 : time < 200 ? 1 : 2, staticQuads.Count);
                    Assert.AreEqual(time < 100 ? 2 : time < 200 ? 1 : 0, dynamicQuads.Count);
                    var expectedA = Expected(time < 100 ? new V3MotionPlan(12, 0, 1, 0, startA, endA, 100).Sample(time).Pose : endA);
                    var expectedB = Expected(time < 200 ? new V3MotionPlan(13, 0, 1, 1, startB, endB, 200).Sample(time).Pose : endB);
                    bool Matches(UIVertex[] q, Vector2[] expected)
                    {
                        Rect uv = V3FaceSheet.UV(3, table.Model.Skin.face);
                        var corners = new[] { new Vector2(uv.xMin, uv.yMax), uv.max, new Vector2(uv.xMax, uv.yMin), uv.min };
                        for (int j = 0; j < 4; j++) if (Vector2.Distance(q[j].position, expected[j]) > 1f || Vector2.Distance(q[j].uv0, corners[j]) > .000001f) return false;
                        return true;
                    }
                    var a = time < 100 ? dynamicQuads[0] : staticQuads[0];
                    var b = time < 100 ? dynamicQuads[1] : time < 200 ? dynamicQuads[0] : staticQuads[1];
                    Assert.IsTrue(Matches(a, expectedA)); Assert.IsTrue(Matches(b, expectedB));
                    if (Vector2.Distance(expectedA[0], expectedB[0]) > 2f) Assert.IsFalse(Matches(a, expectedB));
                    var corrupted = (UIVertex[])a.Clone(); corrupted[1].position += new Vector3(5, 0, 0);
                    Assert.IsFalse(Matches(corrupted, expectedA), "A correct first corner must not conceal a damaged quad.");
                }
            }
            finally { UnityEngine.Object.DestroyImmediate(staticGo); UnityEngine.Object.DestroyImmediate(dynamicGo); UnityEngine.Object.DestroyImmediate(texture); }
        }

        [TestCase(.6f, 1)]
        [TestCase(1.5f, 7)]
        [TestCase(1.5f, 31)]
        public void DrawToRiverSamplesActualDynamicMeshAndReturnsSlot(float scale, int count)
        {
            var sourceGo = new GameObject("MotionSource", typeof(RectTransform), typeof(CanvasRenderer));
            var movingGo = new GameObject("MotionDynamic", typeof(RectTransform), typeof(CanvasRenderer));
            var texture = new Texture2D(1, 1);
            try
            {
                var source = sourceGo.AddComponent<V3TableGraphic>(); var moving = movingGo.AddComponent<V3TableGraphic>();
                source.rectTransform.sizeDelta = moving.rectTransform.sizeDelta = new Vector2(1080, 600);
                source.InitTextureForTest(texture); moving.InitTextureForTest(texture);
                source.Model.Skin.scales[0] = scale; source.Model.Skin.scales[4] = scale;
                source.Model.Drawn = 3; source.Model.DrawnDisabled = true; source.Model.DrawnMarked = true;
                source.Model.Hand.Add(0); source.Model.DoraIndicators.Add(2);
                Assert.IsTrue(source.TryOwnDrawFace(out var start));
                Assert.IsTrue(V3DoraRules.IsDoraOrRedFive(3, source.Model.DoraIndicators));
                using var beforeMesh = new VertexHelper();
                PopulateMethod.Invoke(source, new object[] { beforeMesh });
                source.Model.DrawnMarked = false;
                using var beforeUnmarked = new VertexHelper(); PopulateMethod.Invoke(source, new object[] { beforeUnmarked });
                var startMarks = MeshDifference(beforeMesh, beforeUnmarked);
                Assert.IsNotEmpty(startMarks, "The source marking must produce actual geometry.");
                source.Model.DrawnMarked = true;
                source.Model.Drawn = -1;
                using var beforeAbsent = new VertexHelper(); PopulateMethod.Invoke(source, new object[] { beforeAbsent });
                var startTileQuads = MeshDifference(beforeMesh, beforeAbsent);
                bool IsShadow(UIVertex[] q) => q[0].color.r == 8 && q[0].color.g == 19 && q[0].color.b == 38 && q[0].color.a > 0;
                var startShadows = startTileQuads.FindAll(IsShadow);
                Assert.IsNotEmpty(startShadows, "The source tile shadow must be isolated from the rest of the table.");
                for (int i = 0; i < count; i++) { source.Model.Public[0].River.Add(i == count - 1 ? 3 : 0); source.Model.Public[0].RiverMarked.Add(i == count - 1); }
                Assert.IsTrue(source.TryOwnRiverFace(count - 1, out var end));
                var scheduler = new V3MotionScheduler();
                Assert.IsTrue(scheduler.TryAdd(new V3MotionPlan(13, 0, 10, 0, start, end, 180, count - 1, 3, true, endMarked: true, startDisabled: true), 0));
                const BindingFlags flags = BindingFlags.Instance | BindingFlags.NonPublic;
                typeof(V3TableGraphic).GetField("Motions", flags)!.SetValue(source, scheduler);
                typeof(V3TableGraphic).GetField("Motions", flags)!.SetValue(moving, scheduler);
                typeof(V3TableGraphic).GetField("MotionLayer", flags)!.SetValue(moving, true);
                moving.Model = source.Model;
                int GlyphCount(VertexHelper mesh)
                {
                    return ExtractGlyphQuads(mesh, 3, source.Model.Skin.face).Count;
                }
                UIVertex GlyphFirst(VertexHelper mesh)
                {
                    var quads = ExtractGlyphQuads(mesh, 3, source.Model.Skin.face);
                    Assert.AreEqual(1, quads.Count); return quads[0][0];
                }
                UIVertex[] GlyphQuad(VertexHelper mesh)
                {
                    var quads = ExtractGlyphQuads(mesh, 3, source.Model.Skin.face);
                    Assert.AreEqual(1, quads.Count); return quads[0];
                }
                UIVertex[] SweepQuad(VertexHelper mesh)
                {
                    var v = new UIVertex();
                    for (int i = 0; i + 3 < mesh.currentVertCount; i++)
                    {
                        mesh.PopulateUIVertex(ref v, i);
                        if (v.uv2.x < .5f || Mathf.Abs(v.uv1.x) > .000001f || Mathf.Abs(v.uv1.y - 1f) > .000001f) continue;
                        var q = new UIVertex[4]; for (int j = 0; j < 4; j++) mesh.PopulateUIVertex(ref q[j], i + j); return q;
                    }
                    Assert.Fail("Target sweep quad missing"); return Array.Empty<UIVertex>();
                }
                Assert.AreEqual(1, GlyphCount(beforeMesh));
                UIVertex beforeGlyph = GlyphFirst(beforeMesh);
                UIVertex[]? beforeHandoff = null;
                UIVertex[]? sweepHandoff = null;
                List<UIVertex[]>? handoffQuads = null;
                foreach (long at in new long[] { 0, 90, 179 })
                {
                    typeof(V3TableGraphic).GetField("MotionNow", flags)!.SetValue(moving, at);
                    using var staticMesh = new VertexHelper(); using var motionMesh = new VertexHelper();
                    PopulateMethod.Invoke(source, new object[] { staticMesh }); PopulateMethod.Invoke(moving, new object[] { motionMesh });
                    Assert.AreEqual(1, source.LastHiddenRiverSlotCount);
                    Assert.AreEqual(1, moving.LastMotionTileCount);
                    Assert.Greater(motionMesh.currentVertCount, 0);
                    Assert.AreEqual(1, GlyphCount(staticMesh) + GlyphCount(motionMesh), "The entity must appear in exactly one layer.");
                    Assert.Greater(moving.LastSweepQuadCount, 0, "The chosen face must exercise sweep rendering.");
                    UIVertex glyph = GlyphFirst(motionMesh);
                    if (at == 0)
                    {
                        Assert.LessOrEqual(Vector2.Distance(glyph.position, beforeGlyph.position), 1f);
                        Assert.AreEqual(beforeGlyph.color, glyph.color, "Disabled starting glyph tint must match the static source.");
                        Assert.AreEqual(beforeGlyph.uv0, glyph.uv0);
                        var expectedQuad = GlyphQuad(beforeMesh); var actualQuad = GlyphQuad(motionMesh);
                        for (int j = 0; j < 4; j++)
                        {
                            Assert.LessOrEqual(Vector2.Distance(expectedQuad[j].position, actualQuad[j].position), 1f);
                            Assert.AreEqual(expectedQuad[j].color, actualQuad[j].color);
                            Assert.AreEqual(expectedQuad[j].uv0, actualQuad[j].uv0);
                            Assert.AreEqual(expectedQuad[j].uv1, actualQuad[j].uv1);
                            Assert.AreEqual(expectedQuad[j].uv2, actualQuad[j].uv2);
                        }
                        var expectedSweep = SweepQuad(beforeMesh); var actualSweep = SweepQuad(motionMesh);
                        for (int j = 0; j < 4; j++)
                        {
                            Assert.LessOrEqual(Vector2.Distance(expectedSweep[j].position, actualSweep[j].position), 1f);
                            Assert.AreEqual(expectedSweep[j].uv1, actualSweep[j].uv1);
                            Assert.AreEqual(expectedSweep[j].uv2, actualSweep[j].uv2);
                            Assert.AreEqual(expectedSweep[j].color, actualSweep[j].color);
                        }
                        var dynamicQuads = MeshQuads(motionMesh);
                        foreach (var q in startMarks) Assert.IsTrue(dynamicQuads.Exists(actual => SameQuad(q, actual)), "A source marking quad is missing or misaligned.");
                        foreach (var q in startShadows) Assert.IsTrue(dynamicQuads.Exists(actual => SameQuad(q, actual)), "A source shadow quad is missing or misaligned.");
                        var unmarkedScheduler = new V3MotionScheduler();
                        Assert.IsTrue(unmarkedScheduler.TryAdd(new V3MotionPlan(13, 0, 10, 0, start, end, 180, count - 1, 3, false, endMarked: false, startDisabled: true), 0));
                        typeof(V3TableGraphic).GetField("Motions", flags)!.SetValue(moving, unmarkedScheduler);
                        using var unmarkedMotion = new VertexHelper(); PopulateMethod.Invoke(moving, new object[] { unmarkedMotion });
                        var negativeQuads = MeshQuads(unmarkedMotion);
                        Assert.IsFalse(startMarks.TrueForAll(q => negativeQuads.Exists(actual => SameQuad(q, actual))), "An unmarked dynamic tile must not pass the marked comparison.");
                        typeof(V3TableGraphic).GetField("Motions", flags)!.SetValue(moving, scheduler);
                    }
                    if (at == 179)
                    {
                        beforeHandoff = GlyphQuad(motionMesh);
                        sweepHandoff = SweepQuad(motionMesh);
                        handoffQuads = MeshQuads(motionMesh);
                        Vector2 center = new Vector2((end.A.X + end.B.X + end.C.X + end.D.X) / 4f,
                            (end.A.Y + end.B.Y + end.C.Y + end.D.Y) / 4f);
                        Vector2 corner = Vector2.Lerp(center, new Vector2(end.A.X, end.A.Y), .89f);
                        Vector2 expectedCorner = new Vector2(source.rectTransform.rect.xMin + corner.x, source.rectTransform.rect.yMax - corner.y);
                        Assert.LessOrEqual(Vector2.Distance(glyph.position, expectedCorner), 1f, "Moving glyph must approach the target slot.");
                    }
                    var sweep = new UIVertex(); bool hasSweep = false;
                    for (int i = 0; i < motionMesh.currentVertCount; i++)
                    { motionMesh.PopulateUIVertex(ref sweep, i); if (sweep.uv2.x > .5f) { hasSweep = true; break; } }
                    Assert.IsTrue(hasSweep, "Sweep vertices must carry the shader flag.");
                    Assert.That(sweep.uv1.x, Is.InRange(0f, 1f));
                    Assert.IsTrue(scheduler.Tracks[0].Sample(at).DynamicOwnsTile);
                }
                source.Model.Drawn = 3;
                using (var badStatic = new VertexHelper()) using (var badMotion = new VertexHelper())
                {
                    PopulateMethod.Invoke(source, new object[] { badStatic }); PopulateMethod.Invoke(moving, new object[] { badMotion });
                    Assert.AreEqual(2, GlyphCount(badStatic) + GlyphCount(badMotion), "Negative control must detect a retained source tile.");
                }
                source.Model.Drawn = -1;
                Assert.IsTrue(scheduler.Advance(180));
                using var afterStatic = new VertexHelper(); using var afterMotion = new VertexHelper();
                PopulateMethod.Invoke(source, new object[] { afterStatic }); PopulateMethod.Invoke(moving, new object[] { afterMotion });
                Assert.AreEqual(0, source.LastHiddenRiverSlotCount);
                Assert.AreEqual(0, moving.LastMotionTileCount);
                Assert.AreEqual(0, afterMotion.currentVertCount);
                Assert.AreEqual(1, GlyphCount(afterStatic));
                Assert.IsTrue(source.Model.Public[0].RiverMarked[count - 1]);
                source.Model.Public[0].RiverMarked[count - 1] = false;
                using var afterUnmarked = new VertexHelper(); PopulateMethod.Invoke(source, new object[] { afterUnmarked });
                var endMarks = MeshDifference(afterStatic, afterUnmarked);
                Assert.IsNotEmpty(endMarks, "The river marking must produce actual geometry.");
                source.Model.Public[0].River.RemoveAt(count - 1);
                source.Model.Public[0].RiverMarked.RemoveAt(count - 1);
                using var afterAbsent = new VertexHelper(); PopulateMethod.Invoke(source, new object[] { afterAbsent });
                var endTile = MeshDifference(afterStatic, afterAbsent);
                var endShadows = endTile.FindAll(IsShadow);
                Assert.IsNotEmpty(endShadows, "The target river side must cast its projected shadow.");
                var endSideLayers = new List<UIVertex[]>();
                for (int i = 0; i + 2 < endTile.Count; i++)
                {
                    if (!IsShadow(endTile[i])) continue;
                    endSideLayers.Add(endTile[i + 1]); endSideLayers.Add(endTile[i + 2]);
                }
                Assert.IsNotEmpty(endSideLayers, "The target river side must include its layered edge.");
                Assert.IsNotNull(handoffQuads);
                foreach (var q in endMarks) Assert.IsTrue(handoffQuads!.Exists(actual => SameQuad(q, actual)), "River marking missing before handoff.");
                foreach (var q in endShadows) Assert.IsTrue(handoffQuads!.Exists(actual => SameQuad(q, actual)), "Projected side shadow missing before handoff.");
                foreach (var q in endSideLayers) Assert.IsTrue(handoffQuads!.Exists(actual => SameQuad(q, actual)), "Projected side layer missing before handoff.");
                var unmarkedEndPlan = new V3MotionScheduler();
                Assert.IsTrue(unmarkedEndPlan.TryAdd(new V3MotionPlan(13, 0, 10, 0, start, end, 180, count - 1, 3, false, endMarked: false, startDisabled: true), 0));
                source.Model.Public[0].River.Add(3); source.Model.Public[0].RiverMarked.Add(false);
                typeof(V3TableGraphic).GetField("Motions", flags)!.SetValue(moving, unmarkedEndPlan);
                typeof(V3TableGraphic).GetField("MotionNow", flags)!.SetValue(moving, 179L);
                using var unmarkedEnd = new VertexHelper(); PopulateMethod.Invoke(moving, new object[] { unmarkedEnd });
                var unmarkedEndQuads = MeshQuads(unmarkedEnd);
                Assert.IsFalse(endMarks.TrueForAll(q => unmarkedEndQuads.Exists(actual => SameQuad(q, actual))), "An unmarked landing must fail the marked mesh comparison.");
                source.Model.Public[0].RiverMarked[count - 1] = true;
                typeof(V3TableGraphic).GetField("Motions", flags)!.SetValue(moving, scheduler);
                UIVertex landed = GlyphFirst(afterStatic);
                var landedQuad = GlyphQuad(afterStatic);
                var landedSweep = SweepQuad(afterStatic);
                Assert.IsNotNull(sweepHandoff);
                bool SweepDirectionMatches(UIVertex[] first, UIVertex[] second)
                {
                    for (int j = 0; j < 4; j++) if (first[j].uv1 != second[j].uv1 || first[j].uv2 != second[j].uv2) return false;
                    return true;
                }
                Assert.IsTrue(SweepDirectionMatches(sweepHandoff!, landedSweep));
                var flipped = (UIVertex[])sweepHandoff!.Clone(); var savedUv = flipped[1].uv1; flipped[1].uv1 = flipped[2].uv1; flipped[2].uv1 = savedUv;
                Assert.IsFalse(SweepDirectionMatches(flipped, landedSweep), "A flipped sweep must fail the direction check.");
                for (int j = 0; j < 4; j++)
                {
                    Assert.LessOrEqual(Vector2.Distance(sweepHandoff![j].position, landedSweep[j].position), 1f);
                    Assert.AreEqual(landedSweep[j].uv1, sweepHandoff[j].uv1);
                    Assert.AreEqual(landedSweep[j].uv2, sweepHandoff[j].uv2);
                    Assert.LessOrEqual(Math.Abs(landedSweep[j].color.a - sweepHandoff[j].color.a), 2);
                }
                Assert.IsNotNull(beforeHandoff);
                for (int j = 0; j < 4; j++)
                {
                    Assert.LessOrEqual(Vector2.Distance(beforeHandoff![j].position, landedQuad[j].position), 1f);
                    Assert.AreEqual(landedQuad[j].uv0, beforeHandoff[j].uv0);
                }
                Vector2 faceCenter = new Vector2((end.A.X + end.B.X + end.C.X + end.D.X) / 4f,
                    (end.A.Y + end.B.Y + end.C.Y + end.D.Y) / 4f);
                Vector2 landedCorner = Vector2.Lerp(faceCenter, new Vector2(end.A.X, end.A.Y), .89f);
                Vector2 expected = new Vector2(source.rectTransform.rect.xMin + landedCorner.x,
                    source.rectTransform.rect.yMax - landedCorner.y);
                Assert.LessOrEqual(Vector2.Distance(landed.position, expected), 1f, "The restored glyph must be in the intended river slot.");
            }
            finally { UnityEngine.Object.DestroyImmediate(sourceGo); UnityEngine.Object.DestroyImmediate(movingGo); UnityEngine.Object.DestroyImmediate(texture); }
        }

        [TestCase(1, -36f)]
        [TestCase(31, 70f)]
        public void MotionRiverSideContainsProjectedDepthVertex(int count, float projectedU)
        {
            var staticGo = new GameObject("StaticRiver", typeof(RectTransform), typeof(CanvasRenderer));
            var movingGo = new GameObject("MovingRiver", typeof(RectTransform), typeof(CanvasRenderer));
            var texture = new Texture2D(1, 1);
            try
            {
                var original = staticGo.AddComponent<V3TableGraphic>();
                var moving = movingGo.AddComponent<V3TableGraphic>();
                original.rectTransform.sizeDelta = moving.rectTransform.sizeDelta = new Vector2(1080, 600);
                original.InitTextureForTest(texture); moving.InitTextureForTest(texture);
                for (int i = 0; i < count; i++) original.Model.Public[0].River.Add(3);
                original.Model.Skin.riverDepth = 200;
                moving.Model = original.Model;
                Assert.IsTrue(original.TryOwnRiverFace(count - 1, out var end));
                var scheduler = new V3MotionScheduler();
                Assert.IsTrue(scheduler.TryAdd(new V3MotionPlan(13, 0, 1, 0, end, end, 180, count - 1, 3), 0));
                const BindingFlags flags = BindingFlags.Instance | BindingFlags.NonPublic;
                typeof(V3TableGraphic).GetField("MotionLayer", flags)!.SetValue(moving, true);
                typeof(V3TableGraphic).GetField("Motions", flags)!.SetValue(moving, scheduler);
                typeof(V3TableGraphic).GetField("MotionNow", flags)!.SetValue(moving, 179L);
                using var staticMesh = new VertexHelper();
                using var motionMesh = new VertexHelper();
                PopulateMethod.Invoke(original, new object[] { staticMesh });
                PopulateMethod.Invoke(moving, new object[] { motionMesh });
                Vector2 projected = V3TableGraphic.MapPoint(4, V3TableGraphic.Project(0, projectedU, 55, 5.2f, true, original.Perspective), original.Model.Skin);
                Vector2 expected = new Vector2(original.rectTransform.rect.xMin + projected.x,
                    original.rectTransform.rect.yMax - projected.y);
                float Distance(VertexHelper mesh)
                {
                    var vertex = new UIVertex(); float best = float.MaxValue;
                    for (int i = 0; i < mesh.currentVertCount; i++)
                    { mesh.PopulateUIVertex(ref vertex, i); best = Mathf.Min(best, Vector2.Distance(expected, vertex.position)); }
                    return best;
                }
                Assert.LessOrEqual(Distance(staticMesh), 1f);
                Assert.LessOrEqual(Distance(motionMesh), 1f, "Projected upper depth must be drawn by the moving tile.");
            }
            finally { UnityEngine.Object.DestroyImmediate(staticGo); UnityEngine.Object.DestroyImmediate(movingGo); UnityEngine.Object.DestroyImmediate(texture); }
        }

        [Test]
        public void MotionStartUsesTheStaticDrawSlotCapAndFace()
        {
            var go = new GameObject("MotionStart", typeof(RectTransform), typeof(CanvasRenderer));
            try
            {
                var graphic = go.AddComponent<V3TableGraphic>();
                graphic.Model.Hand.Add(0);
                graphic.Model.Drawn = 3;
                graphic.Model.Selected = 1;
                graphic.Model.Skin.scales[0] = .92f;
                graphic.Model.Skin.offsets[0] = new Vector2(4, -7);
                var outline = new Vector2[6];
                Assert.IsTrue(graphic.TryGetOwnTileOutlinePoints(1, outline));
                Assert.IsTrue(graphic.TryOwnDrawFace(out var pose));
                Assert.LessOrEqual(Vector2.Distance(outline[0], new Vector2(pose.TopA.X, pose.TopA.Y)), 1f);
                Assert.LessOrEqual(Vector2.Distance(outline[1], new Vector2(pose.TopB.X, pose.TopB.Y)), 1f);
                Assert.LessOrEqual(Vector2.Distance(outline[5], new Vector2(pose.A.X, pose.A.Y)), 1f);
                Assert.LessOrEqual(Vector2.Distance(outline[2], new Vector2(pose.B.X, pose.B.Y)), 1f);
                Assert.LessOrEqual(Vector2.Distance(outline[3], new Vector2(pose.C.X, pose.C.Y)), 1f);
                Assert.LessOrEqual(Vector2.Distance(outline[4], new Vector2(pose.D.X, pose.D.Y)), 1f);
            }
            finally { UnityEngine.Object.DestroyImmediate(go); }
        }

        [Test]
        public void MotionRiverEndpointMatchesStaticMeshAcrossRowsAndSizes()
        {
            var go = new GameObject("MotionGeometry", typeof(RectTransform), typeof(CanvasRenderer));
            var texture = new Texture2D(1, 1);
            try
            {
                var graphic = go.AddComponent<V3TableGraphic>();
                graphic.InitTextureForTest(texture);
                graphic.Model.HasBoardData = true;
                graphic.Model.Skin.scales[4] = .93f;
                graphic.Model.Skin.offsets[4] = new Vector2(7, -3);
                foreach (Vector2 size in new[] { new Vector2(1080, 600), new Vector2(1280, 720), new Vector2(1024, 768) })
                foreach (int count in new[] { 1, 6, 7, 13, 19, 25, 31 })
                {
                    graphic.rectTransform.sizeDelta = size;
                    graphic.Model.Public[0].River.Clear();
                    for (int i = 0; i < count; i++) graphic.Model.Public[0].River.Add(i % 34);
                    graphic.Model.Public[0].Marker = count > 2 ? 2 : 0;
                    Assert.IsTrue(graphic.TryOwnRiverFace(count - 1, out var pose));
                    using var mesh = new VertexHelper();
                    PopulateMethod.Invoke(graphic, new object[] { mesh });
                    var rect = graphic.rectTransform.rect;
                    foreach (var point in new[] { pose.A, pose.B, pose.C, pose.D })
                    {
                        var expected = new Vector2(rect.xMin + point.X * rect.width / 1080f,
                            rect.yMax - point.Y * rect.height / 600f);
                        float best = float.MaxValue;
                        var vertex = new UIVertex();
                        for (int i = 0; i < mesh.currentVertCount; i++)
                        {
                            mesh.PopulateUIVertex(ref vertex, i);
                            best = Mathf.Min(best, Vector2.Distance(expected, vertex.position));
                        }
                        Assert.LessOrEqual(best, 1f, $"size={size} count={count}");
                    }
                }
            }
            finally { UnityEngine.Object.DestroyImmediate(go); UnityEngine.Object.DestroyImmediate(texture); }
        }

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
            CollectionAssert.AreEqual(new uint[] { 91, 1, 19, 0 }, unsorted.HandTileIds);
            Assert.AreEqual(55u, unsorted.DrawnTileId);
            Assert.AreEqual(36, unsorted.Drawn);

            V3TableRenderState sorted = PlayerTableV3Mapper.Map(view, null, sortOwnHand: true);
            CollectionAssert.AreEqual(new[] { 0, 0, 34, 35 }, sorted.Hand);
            CollectionAssert.AreEqual(new uint[] { 0, 1, 19, 91 }, sorted.HandTileIds);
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
        public void HandMotionStopsWhenSameFaceEntitiesSwapSlots()
        {
            var go = new GameObject("EntityReorderFence", typeof(RectTransform));
            try
            {
                var view = go.AddComponent<V3TableView>();
                view.Initialize(V3TableThemeLoader.Load(), null, renderOwnHand: true);
                var state = new V3TableRenderState { HasBoardData = true, IsPrivateAuthorized = true };
                state.Hand.AddRange(new[] { 0, 0 }); state.HandTileIds.AddRange(new uint[] { 0, 1 });
                view.ApplyState(state);
                Assert.IsTrue(view.TryCaptureOwnSlot(0, out var hand, out _, out _));
                Assert.IsTrue(view.TryCaptureOwnSlot(1, out var wall, out _, out _));
                Assert.IsTrue(view.BeginConfirmedBeamSwap(1, 2, 7, 1, 0, 0, false, wall, hand, false));
                var sorted = new V3TableRenderState { HasBoardData = true, IsPrivateAuthorized = true };
                sorted.Hand.AddRange(new[] { 0, 0 }); sorted.HandTileIds.AddRange(new uint[] { 1, 0 });
                view.ApplyState(sorted);
                Assert.AreEqual(0, view.ActiveMotionCount, "Identical faces do not make different physical entities interchangeable.");
            }
            finally { UnityEngine.Object.DestroyImmediate(go); }
        }

        [Test]
        public void MarkPulseUsesAuthorizedPhysicalEntitiesAndClearsOnRevocation()
        {
            var go = new GameObject("MarkPulseTest", typeof(RectTransform));
            try
            {
                var view = go.AddComponent<V3TableView>();
                view.Initialize(V3TableThemeLoader.Load(), null, renderOwnHand: true);
                var state = new V3TableRenderState { HasBoardData = true, IsPrivateAuthorized = true };
                state.Hand.AddRange(new[] { 0, 0, 34, 1 });
                state.HandTileIds.AddRange(new uint[] { 0, 1, 19, 4 });
                state.HandMarked.AddRange(new[] { true, true, true, true });
                state.AuthorizedMarkedIds.UnionWith(new uint[] { 0, 1, 19, 4 });
                view.ApplyState(state);
                var field = typeof(V3TableView).GetField("_markPulseIds", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance)!;
                var ids = (System.Collections.Generic.HashSet<uint>)field.GetValue(view);
                view.BeginConfirmedMarkPulse(new uint[] { 0, 1, 19, 4 });
                Assert.AreEqual(4, ids.Count);
                var startField = typeof(V3TableView).GetField("_markPulseStart", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance)!;
                var update = typeof(V3TableView).GetMethod("Update", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance)!;
                var badge = view.GetOwnSlotButton(0)!.transform.Find("V3OwnTileMarkBadge").GetComponent<Image>();
                startField.SetValue(view, (long)(Time.realtimeSinceStartupAsDouble * 1000.0) - 50L);
                update.Invoke(view, null);
                Assert.AreEqual(0f, badge.color.a, .01f, "The corner badge is hidden while the outline brightens.");
                startField.SetValue(view, (long)(Time.realtimeSinceStartupAsDouble * 1000.0) - 175L);
                update.Invoke(view, null);
                Assert.That(badge.color.a, Is.InRange(.35f, .65f), "The badge appears during the 150ms contraction.");
                view.BeginConfirmedMarkPulse(new uint[] { 0, 0, 19, 4 });
                Assert.AreEqual(0, ids.Count);
                view.BeginConfirmedMarkPulse(new uint[] { 0, 1, 19, 4 });
                var moved = new V3TableRenderState { HasBoardData = true, IsPrivateAuthorized = true };
                moved.Hand.AddRange(new[] { 0, 34, 1 });
                moved.HandTileIds.AddRange(new uint[] { 0, 19, 4 });
                moved.HandMarked.AddRange(new[] { true, true, true });
                moved.AuthorizedMarkedIds.UnionWith(new uint[] { 0, 1, 19, 4 });
                view.ApplyState(moved);
                Assert.AreEqual(4, ids.Count, "An authorized group survives a tile leaving the hand.");
                var revoked = new V3TableRenderState { HasBoardData = true, IsPrivateAuthorized = false };
                view.ApplyState(revoked);
                Assert.AreEqual(0, ids.Count);
            }
            finally { UnityEngine.Object.DestroyImmediate(go); }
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

            var responseBoard = new PlayerBoardState(
                true, PlayerGamePhase.ResponseWindow, 0, 0, 0, 0, 0, 1, 50,
                new uint[] { 0u }, scores, new PlayerDiscardState(14u, 1, false, false), false, false, string.Empty,
                Array.Empty<PlayerTableScore>(), Array.Empty<int>(), string.Empty);
            var response = PlayerTableV3Mapper.Map(
                new PlayerTableViewState(id0, TableConnectionState.Ready, responseBoard, callSeats, own0, Array.Empty<PlayerClockState>(), false, Array.Empty<string>()));
            Assert.AreEqual(-1, response.CurrentTurnSeat, "A response window must not highlight the next player.");
            Assert.AreEqual(0, response.LatestDiscardSeat);
            Assert.AreEqual(0, response.LatestDiscardIndex);
            Assert.IsFalse(response.Public[screenSeat1].IsCurrentTurn);

            // 2. A retained discard alone is not evidence of a draw. Confirmed
            // draw and rinshan events may supply the explicit seat hint.
            var boardAfterDraw = new PlayerBoardState(
                true, PlayerGamePhase.Discard, 0, 0, 0, 0, 0, 1, 49,
                new uint[] { 0u }, scores, new PlayerDiscardState(40u, 2, false, false), false, false, string.Empty,
                Array.Empty<PlayerTableScore>(), Array.Empty<int>(), string.Empty);
            V3TableRenderState drawMapped = PlayerTableV3Mapper.Map(
                new PlayerTableViewState(id0, TableConnectionState.Ready, boardAfterDraw, callSeats, own0, Array.Empty<PlayerClockState>(), false, Array.Empty<string>()));
            Assert.IsFalse(drawMapped.Public[screenSeat1].SplitDraw, "LastDiscard alone must not invent a drawn slot.");
            V3TableRenderState confirmedDrawMapped = PlayerTableV3Mapper.Map(
                new PlayerTableViewState(id0, TableConnectionState.Ready, boardAfterDraw, callSeats, own0, Array.Empty<PlayerClockState>(), false, Array.Empty<string>()),
                null, true, new bool?[] { null, true, null, null });
            Assert.IsTrue(confirmedDrawMapped.Public[screenSeat1].SplitDraw, "A confirmed draw supplies the slot fact.");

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
