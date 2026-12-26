#nullable enable
using System;
using System.Collections.Generic;
using System.IO;
using System.Reflection;
using Mahjong.Client;
using Mahjong.Contracts;
using Mahjong.Unity.Table;
using Mahjong.Unity.UI;
using Mahjong.Unity.UI.Prototype;
using Mahjong.Unity.UI.Session;
using NUnit.Framework;
using TMPro;
using UnityEngine;
using UnityEngine.EventSystems;
using UnityEngine.UI;

namespace Mahjong.Unity.Tests.EditMode
{
    [TestFixture]
    public sealed class V3TablePhase4EditModeTests
    {
        [Test]
        public void TenpaiPreviewsFirstRoundWestAfterPonThenKeepsTheSameWaits()
        {
            var s = new V3TableRenderState { HasBoardData = true, IsPrivateAuthorized = true, ShowTenpai = true };
            s.Public[0].Groups.Add(new V3Group(new[] { 0, 0, 0 }, 2, tileIds: new uint?[] { 2, 3, 0 }));
            s.HandTileIds.AddRange(new uint[] { 5, 4, 15, 14, 12, 21, 26, 24, 31, 34, 118 });
            s.Public[2].RiverTileIds.Add(18);
            s.WallSlots.Add(new V3WallSlot { CandidateTileId = 16, Face = 4 });
            var hint = new V3Tenpai();
            hint.Evaluate(s);
            Assert.AreEqual(0, hint.Waits.Count);
            s.Selected = 10;
            s.TenpaiPreview = true;
            hint.Evaluate(s);
            Assert.AreEqual(2, hint.Waits.Count);
            Assert.AreEqual(4, hint.Waits[0].Face);
            Assert.AreEqual(3, hint.Waits[0].Unseen);
            Assert.AreEqual(7, hint.Waits[1].Face);
            Assert.AreEqual(3, hint.Waits[1].Unseen);
            Assert.IsFalse(hint.Furiten);

            s.TenpaiPreview = false;
            s.Selected = -1;
            s.HandTileIds.RemoveAt(10);
            s.Public[0].RiverTileIds.Add(118);
            hint.Evaluate(s);
            Assert.AreEqual(2, hint.Waits.Count);
            Assert.IsFalse(hint.Furiten);
            s.Furiten = true;
            hint.Evaluate(s);
            Assert.IsTrue(hint.Furiten);
            s.Furiten = false;
            s.OwnDiscardHistory.Add(19);
            hint.Evaluate(s);
            Assert.IsTrue(hint.Furiten);
        }

        [Test]
        public void TenpaiCountsRedFiveOnceAndClearsPrivateWaits()
        {
            var s = new V3TableRenderState { HasBoardData = true, IsPrivateAuthorized = true, ShowTenpai = true };
            s.HandTileIds.AddRange(new uint[] { 0, 4, 8, 36, 40, 44, 72, 76, 80, 108, 109, 110, 16 });
            s.DrawnTileId = 19;
            var hint = new V3Tenpai();
            hint.Evaluate(s);
            Assert.AreEqual(1, hint.Waits.Count);
            Assert.AreEqual(4, hint.Waits[0].Face);
            Assert.AreEqual(2, hint.Waits[0].Unseen);
            Assert.IsFalse(hint.Furiten);
            s.Selected = 13;
            s.TenpaiPreview = true;
            s.Public[3].KnownHandTileIds.Add(17);
            s.DoraIndicatorIds.Add(18);
            s.Public[2].RiverTileIds.Add(17);
            hint.Evaluate(s);
            Assert.AreEqual(0, hint.Waits[0].Unseen);
            Assert.IsTrue(hint.Furiten);
            s.IsPrivateAuthorized = false;
            hint.Evaluate(s);
            Assert.AreEqual(0, hint.Waits.Count);
            Assert.IsFalse(hint.Furiten);
        }

        [Test]
        public void TenpaiHandlesSevenPairsAndAllThirteenOrphans()
        {
            var s = new V3TableRenderState { HasBoardData = true, IsPrivateAuthorized = true, ShowTenpai = true };
            var hint = new V3Tenpai();
            s.HandTileIds.AddRange(new uint[] { 0, 1, 4, 5, 8, 9, 12, 13, 16, 17, 20, 21, 108 });
            hint.Evaluate(s);
            Assert.AreEqual(1, hint.Waits.Count);
            Assert.AreEqual(27, hint.Waits[0].Face);
            s.HandTileIds.Clear();
            s.HandTileIds.AddRange(new uint[] { 0, 32, 36, 68, 72, 104, 108, 112, 116, 120, 124, 128, 132 });
            hint.Evaluate(s);
            Assert.AreEqual(13, hint.Waits.Count);
            foreach (var wait in hint.Waits) Assert.AreEqual(3, wait.Unseen);
            s.ShowTenpai = false;
            hint.Evaluate(s);
            Assert.AreEqual(0, hint.Waits.Count);
        }

        [Test]
        public void OpeningGrantRequiresExactBindingControlAndCompleteFirstProjection()
        {
            var room = new RoomId("room1");
            var binding = new TableSessionBinding(new SessionId("s1"), room, "table", ProtocolRole.Player, 0,
                new ConnectionEpoch(1), new OwnerEpoch(1), new BindingEpoch(1),
                new RequestScope(new RequestScopeId("scope1"), "account", ProtocolRole.Player, room, 0, 1000),
                new StreamBaseline(new StateVersion(0), new EventSeq(0), new StreamCursor(new StreamVersion(0), new ProjectionSeq(0))));
            var grant = new V3OpeningGrant("match", "round", 1, new SessionBindingView(binding), 1, 0, 0, () => true);
            Assert.IsTrue(grant.Allows(OpeningProjection()));
            Assert.IsFalse(grant.Allows(OpeningProjection(round: "other")));
            Assert.IsFalse(grant.Allows(OpeningProjection(version: 1)));
            Assert.IsFalse(grant.Allows(OpeningProjection(controlEpoch: 2)));
            Assert.IsFalse(grant.Allows(OpeningProjection(authorized: false)));
            Assert.IsFalse(grant.Allows(OpeningProjection(wall: 68)));
            Assert.IsFalse(grant.Allows(OpeningProjection(indicator: false)));
            Assert.IsFalse(grant.Allows(OpeningProjection(publicSeatMissing: true)));
            Assert.IsFalse(grant.Allows(OpeningProjection(phase: PlayerGamePhase.ResponseWindow)));
            Assert.IsFalse(grant.Allows(OpeningProjection(phase: PlayerGamePhase.KanDraw)));
            Assert.IsFalse(grant.Allows(OpeningProjection(finished: true)));
            var revoked = new V3OpeningGrant("match", "round", 1, new SessionBindingView(binding), 1, 0, 0, () => false);
            Assert.IsFalse(revoked.Allows(OpeningProjection()));
            var unknown = new V3OpeningGrant("match", "round", 1, new SessionBindingView(binding), 1, 0, 0);
            Assert.IsFalse(unknown.Allows(OpeningProjection()));
        }

        private static PlayerTableViewState OpeningProjection(string round = "round", ulong version = 0,
            ulong controlEpoch = 1, bool authorized = true, uint wall = 69, bool indicator = true, bool publicSeatMissing = false,
            PlayerGamePhase phase = PlayerGamePhase.Discard, bool finished = false)
        {
            var identity = new PlayerTableIdentity(1, "s1", "room1", round, PlayerTableRole.Player, 0,
                1, 1, 1, version, 0, 0, 0, authorized, "scope1");
            var board = new PlayerBoardState(true, phase, 0, 0, 0, 0, 1, 1, wall,
                indicator ? new uint[] { 120 } : Array.Empty<uint>(), Array.Empty<PlayerTableScore>(), null, false, finished,
                "", Array.Empty<PlayerTableScore>(), Array.Empty<int>(), "");
            var seats = new PlayerSeatState[4];
            for (int seat = 0; seat < 4; seat++)
                seats[seat] = new PlayerSeatState(seat, !(publicSeatMissing && seat == 2), (uint)(seat == 1 ? 14 : 13),
                    false, Array.Empty<PlayerDiscardState>(), Array.Empty<PlayerMeldState>(), false);
            var tiles = new uint[13]; for (uint i = 0; i < tiles.Length; i++) tiles[i] = i;
            var own = new PlayerOwnState(0, round, tiles, null, Array.Empty<uint>(), Array.Empty<uint>(), false, null,
                Array.Empty<PlayerLegalActionState>(), null, new PlayerControlState(controlEpoch, false, 1));
            return new PlayerTableViewState(identity, TableConnectionState.Ready, board, seats, own,
                Array.Empty<PlayerClockState>(), false, Array.Empty<string>());
        }

        [TestCase(0)] [TestCase(1)] [TestCase(2)] [TestCase(3)]
        public void OpeningViewSamplesTimeAndFastForwardRestoresFinalState(int dealer)
        {
            V3TableView view = CreateV3View(out _, out RectTransform rect, out _);
            var state = new V3TableRenderState { HasBoardData = true, IsPrivateAuthorized = true, ViewerSeat = 0, DealerSeat = dealer, Remaining = 69 };
            uint[] entities = { 0, 4, 8, 12, 16, 17, 19, 20, 24, 28, 32, 36, 40 };
            foreach (uint id in entities) { state.Hand.Add(TileFaceMapper.ToV3FaceIndex(id)); state.HandTileIds.Add(id); state.HandMarked.Add(id == 19); }
            state.AuthorizedMarkedIds.Add(19);
            if (dealer == 0) { state.Drawn = TileFaceMapper.ToV3FaceIndex(60); state.DrawnTileId = 60; }
            for (int seat = 0; seat < 4; seat++) { state.Public[seat].Count = seat == dealer ? 14 : 13; state.Public[seat].SplitDraw = seat == dealer; }
            state.DoraIndicators.Add(TileFaceMapper.ToV3FaceIndex(100));
            state.DoraIndicatorIds.Add(100);
            view.ApplyState(state);
            Assert.IsTrue(view.BeginOpeningPresentation());
            Assert.IsTrue(view.OpeningActive);
            var start = typeof(V3TableView).GetField("_openingStarted", BindingFlags.NonPublic | BindingFlags.Instance)!;
            var sample = typeof(V3TableView).GetMethod("SampleOpening", BindingFlags.NonPublic | BindingFlags.Instance)!;
            var elapsed = typeof(V3TableGraphic).GetField("OpeningElapsed", BindingFlags.NonPublic | BindingFlags.Instance)!;
            start.SetValue(view, 1000L);
            foreach (long t in new long[] { 0, 160, 400, 480, 559, 560, 565 })
            {
                sample.Invoke(view, new object[] { 1000L + t });
                Assert.AreEqual(t, elapsed.GetValue(view.Graphic));
                Assert.AreEqual(t < 160 ? 0 : t < 400 ? 4 : t < 480 ? 13 : dealer == 0 ? 14 : 13,
                    V3OpeningTiming.VisibleCount(0, dealer, t));
                Assert.AreEqual(13, state.HandTileIds.Count);
                CollectionAssert.AreEqual(entities, state.HandTileIds);
                Assert.AreNotEqual(state.Hand[4], state.Hand[6], "The red five and ordinary five keep their physical identities.");
                Assert.IsTrue(state.HandMarked[6]);
                Assert.AreEqual(69, state.Remaining);
                foreach (Vector2 size in new[] { new Vector2(1280, 720), new Vector2(1600, 720) })
                {
                    rect.sizeDelta = size;
                    Canvas.ForceUpdateCanvases();
                    using var mesh = new VertexHelper();
                    PopulateMethod.Invoke(view.Graphic, new object[] { mesh });
                    Assert.Greater(mesh.currentVertCount, 0);
                    for (int seat = 0; seat < 4; seat++)
                        Assert.AreEqual(V3OpeningTiming.VisibleCount(seat, dealer, t), view.Graphic!.LastOpeningSeatTiles[seat]);
                    Assert.AreEqual(t < 180 ? 68 : 0, view.Graphic!.LastOpeningWallBacks);
                    Assert.AreEqual(t >= 560, view.Graphic.LastOpeningIndicatorFaceVisible);
                }
            }
            sample.Invoke(view, new object[] { 1700L });
            Assert.IsFalse(view.OpeningActive);
            Assert.AreEqual(-1L, elapsed.GetValue(view.Graphic));
            foreach (Vector2 size in new[] { new Vector2(1280, 720), new Vector2(1600, 720) })
            {
                rect.sizeDelta = size;
                Canvas.ForceUpdateCanvases();
                view.ApplyState(state);
                Assert.IsTrue(view.Graphic!.TryGetOwnTileNormalizedAnchors(0, out Vector2 expectedMin, out Vector2 expectedMax));
                Assert.IsTrue(view.BeginOpeningPresentation());
                Assert.IsFalse(view.GetOwnSlotButton(0)!.interactable);
                view.FastForwardMotion();
                var hit = (RectTransform)view.GetOwnSlotButton(0)!.transform;
                Assert.Less(Vector2.Distance(expectedMin, hit.anchorMin), .0001f);
                Assert.Less(Vector2.Distance(expectedMax, hit.anchorMax), .0001f);
                Assert.IsTrue(view.GetOwnSlotButton(0)!.interactable);
            }
            view.SetMotionMode(V3MotionMode.Off);
            Assert.IsFalse(view.BeginOpeningPresentation());
        }

        [Test]
        public void OpeningReorderPairsAuthorizedEntitiesAndFallsBackOnAmbiguousOrder()
        {
            V3TableView view = CreateV3View(out _, out _, out _);
            uint[] sorted = { 0, 4, 8, 12, 16, 17, 19, 20, 24, 28, 32, 36, 40 };
            var state = new V3TableRenderState { HasBoardData = true, IsPrivateAuthorized = true, ViewerSeat = 0, DealerSeat = 1, Remaining = 69 };
            foreach (uint id in sorted) { state.HandTileIds.Add(id); state.Hand.Add(TileFaceMapper.ToV3FaceIndex(id)); state.HandMarked.Add(id == 19); }
            state.AuthorizedMarkedIds.Add(19);
            state.DoraIndicators.Add(TileFaceMapper.ToV3FaceIndex(100));
            state.DoraIndicatorIds.Add(100);
            for (int i = 0; i < 4; i++) state.Public[i].Count = i == 1 ? 14 : 13;
            view.ApplyState(state);
            uint[] initial = new uint[13];
            for (int i = 0; i < 13; i++) initial[i] = sorted[(i + 3) % 13];
            Assert.IsTrue(view.BeginOpeningPresentation(initial));
            var sourceField = typeof(V3TableGraphic).GetField("OpeningSources", BindingFlags.NonPublic | BindingFlags.Instance)!;
            var slots = (int[])sourceField.GetValue(view.Graphic)!;
            for (int i = 0; i < 13; i++) Assert.AreEqual((i + 10) % 13, slots[i]);
            Assert.AreEqual(3, slots[6]);
            Assert.IsTrue(state.HandMarked[6]);
            view.FastForwardMotion();
            Assert.IsNull(sourceField.GetValue(view.Graphic));

            uint[] duplicate = (uint[])initial.Clone(); duplicate[0] = duplicate[1];
            Assert.IsTrue(view.BeginOpeningPresentation(duplicate));
            Assert.IsNull(sourceField.GetValue(view.Graphic), "An unproven order uses final slots rather than invented pairing.");
            view.FastForwardMotion();
            Assert.IsTrue(view.BeginOpeningPresentation(sorted));
            slots = (int[])sourceField.GetValue(view.Graphic)!;
            for (int i = 0; i < 13; i++) Assert.AreEqual(i, slots[i], "Manual order must not be rearranged.");
            (state.HandTileIds[0], state.HandTileIds[1]) = (state.HandTileIds[1], state.HandTileIds[0]);
            (state.Hand[0], state.Hand[1]) = (state.Hand[1], state.Hand[0]);
            view.ApplyState(state);
            Assert.IsFalse(view.OpeningActive, "A changed manual order must finish the old animation without mixing identities.");
        }

        private static readonly MethodInfo PopulateMethod = typeof(V3TableGraphic).GetMethod(
            "OnPopulateMesh",
            BindingFlags.NonPublic | BindingFlags.Instance,
            null,
            new[] { typeof(VertexHelper) },
            null)!;

        private readonly List<UnityEngine.Object> _created = new List<UnityEngine.Object>();

        [Test]
        public void WallGeometryKeepsCellCentresUniqueAtDifferentAspectRatios()
        {
            foreach (var size in new[] { new Vector2(1280, 720), new Vector2(1600, 600), new Vector2(800, 900) })
            {
                var centers = new HashSet<Vector2>();
                for (int column = 0; column < 12; column++)
                for (int row = 0; row < 4; row++)
                {
                    Rect rect = V3WallGridGraphic.LiveCell(column, row);
                    Assert.Greater(rect.width, 0);
                    Assert.Greater(rect.height, 0);
                    Assert.IsTrue(centers.Add(Vector2.Scale(rect.center, size)));
                }
                Assert.AreEqual(48, centers.Count);
            }
        }

        [Test]
        public void WallPointerRejectsCandidateChangedBetweenPressAndClick()
        {
            V3TableView view = CreateV3View(out _, out _, out _);
            var eventSystemGo = new GameObject("WallEventSystem", typeof(EventSystem));
            _created.Add(eventSystemGo);
            var system = eventSystemGo.GetComponent<EventSystem>();
            var state = new V3TableRenderState { HasBoardData = true, HasLocalWallPositions = true,
                WallSpan = 1, WallOfferId = "offer", WallAuthorityKey = "binding" };
            state.WallSlots.Add(new V3WallSlot { Kind = 1, Index = 60, Occupied = true,
                Selectable = true, CandidateId = "candidate", CandidateTileId = 19 });
            view.ApplyState(state);
            view.ToggleWall();
            int clicks = 0;
            view.WallSlotClicked += (_, _, _) => clicks++;
            var button = view.transform.Find("V3WallPanel/WallCell_0").GetComponent<Button>();
            ExecuteEvents.Execute(button.gameObject, new PointerEventData(system), ExecuteEvents.pointerDownHandler);
            button.onClick.Invoke();
            Assert.AreEqual(1, clicks);

            ExecuteEvents.Execute(button.gameObject, new PointerEventData(system), ExecuteEvents.pointerDownHandler);
            state.WallSlots[0].CandidateTileId = 16;
            view.ApplyState(state);
            button.onClick.Invoke();
            Assert.AreEqual(1, clicks, "Same face or slot must not hide a changed physical entity.");
            ExecuteEvents.Execute(button.gameObject, new PointerEventData(system), ExecuteEvents.pointerDownHandler);
            state.WallAuthorityKey = "new-control-epoch";
            view.ApplyState(state);
            button.onClick.Invoke();
            Assert.AreEqual(1, clicks, "Control changes invalidate the pointer press.");
        }

        [Test]
        public void WallMappingPreservesHolesAndOnlyShowsAuthorizedOfferCandidates()
        {
            var wall = new PlayerLocalWallPositions(60, 66, new uint[] { 60, 61, 63, 64, 65 }, 2, 1);
            var beam = new PlayerBeamSwapState("r-wall", "offer", new[]
            {
                new PlayerBeamSwapCandidateState(63, null, PlayerBeamSwapSlotKind.Wall, 63, "blind"),
                new PlayerBeamSwapCandidateState(2, 19, PlayerBeamSwapSlotKind.DeadWall, 2, "rinshan"),
                new PlayerBeamSwapCandidateState(4, 19, PlayerBeamSwapSlotKind.DeadWall, 4, "indicator"),
                new PlayerBeamSwapCandidateState(0, null, PlayerBeamSwapSlotKind.Replacement, 0, "replacement")
            }, new uint[] { 0 }, new PlayerCountdown(1000, 0), 8, true);
            var marks = new[] { new PlayerTileMarkGroupState("g", new[]
            {
                new PlayerMarkedTileState(19, "LOCAL_WALL", -1, 64),
                new PlayerMarkedTileState(16, "NOT_VISIBLE", -1, 65)
            }, "r-wall", 0, 2) };
            var view = CreateView(0, PlayerTableRole.Player, true, "r-wall", new uint[] { 0, 1 }, 8,
                doraIndicators: new uint[] { 40 }, markGroups: marks, wall: wall, beam: beam);
            var ordinary = PlayerTableV3Mapper.Map(view);
            Assert.IsFalse(ordinary.WallSlots.Find(s => s.Kind == 1 && s.Index == 63)!.Selectable);
            var selected = PlayerTableV3Mapper.Map(view, null, false, null, null, true, 0);
            Assert.IsFalse(selected.WallSlots.Find(s => s.Kind == 1 && s.Index == 62)!.Occupied);
            Assert.AreEqual(0, selected.WallSlots.Find(s => s.Kind == 1 && s.Index == 63)!.Column);
            Assert.AreEqual(3, selected.WallSlots.Find(s => s.Kind == 1 && s.Index == 63)!.Row);
            Assert.IsTrue(selected.WallSlots.Find(s => s.Kind == 1 && s.Index == 63)!.Selectable);
            Assert.AreEqual(-1, selected.WallSlots.Find(s => s.Kind == 1 && s.Index == 63)!.Face);
            Assert.IsTrue(selected.WallSlots.Find(s => s.Kind == 1 && s.Index == 64)!.Marked);
            Assert.AreEqual(34, selected.WallSlots.Find(s => s.Kind == 1 && s.Index == 64)!.Face);
            Assert.IsFalse(selected.WallSlots.Find(s => s.Kind == 1 && s.Index == 65)!.Marked);
            Assert.IsFalse(selected.WallSlots.Find(s => s.Kind == 2 && s.Index == 4)!.Selectable);
            Assert.IsFalse(selected.WallSlots.Find(s => s.Kind == 2 && s.Index == 0)!.Occupied);
            Assert.IsTrue(selected.WallSlots.Find(s => s.Kind == 2 && s.Index == 2)!.Selectable);
            Assert.IsTrue(selected.WallSlots.Find(s => s.Kind == 3 && s.Index == 0)!.Selectable);
            var expired = PlayerTableV3Mapper.Map(view, null, false, null, null, true, 1000);
            Assert.IsFalse(expired.WallSlots.Find(s => s.Kind == 1 && s.Index == 63)!.Selectable);
            Assert.AreEqual(-1, expired.WallSlots.Find(s => s.Kind == 1 && s.Index == 63)!.Face);
        }

        [Test]
        public void BeamCandidateBecomesInvalidWhenCurrentPositionIsMissingTakenRevealedOrOutOfBounds()
        {
            var candidates = new[] {
                new PlayerBeamSwapCandidateState(63, null, PlayerBeamSwapSlotKind.Wall, 63, "live"),
                new PlayerBeamSwapCandidateState(1, null, PlayerBeamSwapSlotKind.DeadWall, 1, "rinshan"),
                new PlayerBeamSwapCandidateState(4, null, PlayerBeamSwapSlotKind.DeadWall, 4, "dora"),
                new PlayerBeamSwapCandidateState(2, null, PlayerBeamSwapSlotKind.Replacement, 2, "replacement"),
                new PlayerBeamSwapCandidateState(99, null, PlayerBeamSwapSlotKind.Wall, 99, "outside") };
            var beam = new PlayerBeamSwapState("r-wall", "offer", candidates, new uint[] { 0 }, new PlayerCountdown(1000, 0), 8, true);
            var before = CreateView(0, PlayerTableRole.Player, true, "r-wall", new uint[] { 0, 1 }, 8,
                wall: new PlayerLocalWallPositions(60, 66, new uint[] { 60, 63, 65 }, 1, 3), beam: beam);
            var after = CreateView(0, PlayerTableRole.Player, true, "r-wall", new uint[] { 0, 1 }, 8,
                doraIndicators: new uint[] { 40 }, wall: new PlayerLocalWallPositions(60, 66, new uint[] { 60, 65 }, 2, 2), beam: beam);
            for (int i = 0; i < 4; i++) Assert.IsTrue(PlayerTableV3Mapper.IsBeamCandidateSelectable(before.Own, before.Board, candidates[i]));
            foreach (var candidate in candidates) Assert.IsFalse(PlayerTableV3Mapper.IsBeamCandidateSelectable(after.Own, after.Board, candidate));
            Assert.IsFalse(PlayerTableV3Mapper.IsBeamCandidateSelectable(before.Own, before.Board, candidates[4]));
            var mapped = PlayerTableV3Mapper.Map(after, null, false, null, null, true, 0);
            foreach (var slot in mapped.WallSlots) Assert.IsFalse(slot.Selectable);
        }

        [TearDown]
        public void TearDown()
        {
            for (int i = _created.Count - 1; i >= 0; i--)
            {
                if (_created[i] != null)
                {
                    UnityEngine.Object.DestroyImmediate(_created[i]);
                }
            }
            _created.Clear();
        }

        [Test]
        public void OpponentMarkedEntitiesAreAvailableToBubbleWithoutInventingHandSlots()
        {
            var group = new PlayerTileMarkGroupState("g", new[] {
                new PlayerMarkedTileState(0, "OPPONENT_HAND", 3, 0),
                new PlayerMarkedTileState(1, "OPPONENT_HAND", 3, 0),
                new PlayerMarkedTileState(19, "OPPONENT_HAND", 3, 0)
            }, "r-unlocated", 0, 3);
            var view = CreateView(0, PlayerTableRole.Player, true, "r-unlocated", new uint[] { 4, 8 }, 12,
                markGroups: new[] { group });
            var state = PlayerTableV3Mapper.Map(view);
            CollectionAssert.AreEquivalent(new uint[] { 0, 1, 19 }, state.Public[1].KnownHandTileIds);
            Assert.AreEqual(3, state.Public[1].KnownHandFaces.Count);
            Assert.IsEmpty(state.Public[1].KnownHandSlotFaces, "The projection authorizes a seat, not concealed-hand indices.");
        }

        [Test]
        public void OpponentMarks_AuthorizedFixedEndWithoutHandOrder()
        {
            var group = new PlayerTileMarkGroupState("marks", new[] {
                new PlayerMarkedTileState(19, "OPPONENT_HAND", 1, 0),
                new PlayerMarkedTileState(4, "OPPONENT_HAND", 1, 0),
                new PlayerMarkedTileState(4, "OPPONENT_HAND", 1, 0),
                new PlayerMarkedTileState(91, "OPPONENT_HAND", 2, 0),
                new PlayerMarkedTileState(55, "OPPONENT_HAND", 3, 0),
                new PlayerMarkedTileState(23, "NOT_VISIBLE", 3, 0)
            }, "r-inline", 0, 2);
            var state = PlayerTableV3Mapper.Map(CreateView(0, PlayerTableRole.Player, true, "r-inline",
                new uint[] { 8, 12 }, markGroups: new[] { group }));
            var shown = new List<uint>();
            state.CollectOpponentMarks(3, shown);
            CollectionAssert.AreEqual(new uint[] { 4, 19 }, shown);
            Assert.AreEqual(13, state.Public[3].Count);
            Assert.IsEmpty(state.Public[3].KnownHandSlotFaces);
            state.CollectOpponentMarks(2, shown);
            CollectionAssert.AreEqual(new uint[] { 91 }, shown);
            state.CollectOpponentMarks(1, shown);
            CollectionAssert.AreEqual(new uint[] { 55 }, shown);
            state.AuthorizedMarkedIds.Remove(55);
            state.CollectOpponentMarks(1, shown);
            Assert.IsEmpty(shown);
            state.IsPrivateAuthorized = false;
            state.CollectOpponentMarks(3, shown);
            Assert.IsEmpty(shown);
        }

        [Test]
        public void WallPanelKeepsTileGeometryAndUsesInlineExchange()
        {
            V3TableView view = CreateV3View(out _, out RectTransform viewRt, out _);
            viewRt.anchorMin = viewRt.anchorMax = new Vector2(0.5f, 0.5f);
            viewRt.pivot = new Vector2(0.5f, 0.5f);
            viewRt.sizeDelta = new Vector2(1280f, 720f);
            Canvas.ForceUpdateCanvases();

            var panel = (RectTransform)view.transform.Find("V3WallPanel");
            Assert.AreEqual(42f, panel.anchorMin.x * 1280f, 0.1f);
            Assert.AreEqual(12f, (1f - panel.anchorMax.y) * 720f, 0.1f);
            Assert.AreEqual(1196f, panel.rect.width, 0.5f);
            Assert.AreEqual(432f, panel.rect.height, 0.5f);

            Assert.IsNull(panel.Find("WallSwapTray"));
            Assert.IsNull(panel.Find("WallClearSelection"));
            Assert.IsFalse(panel.Find("WallConfirm").gameObject.activeSelf);
            Assert.IsFalse(view.transform.Find("WallDragTile").gameObject.activeSelf);
            Assert.IsFalse(view.transform.Find("WallDragTile").GetComponent<UnityEngine.UI.Graphic>().raycastTarget);

            for (int col = 0; col < WallSlotLayout.ColumnsPerPage; col++)
            for (int row = 0; row < WallSlotLayout.Rows; row++)
            {
                Rect cellNorm = V3WallGridGraphic.LiveCell(col, row);
                var btn = (RectTransform)view.transform.Find("V3WallPanel/WallCell_" + (col * 4 + row));
                Assert.AreEqual(cellNorm.xMin, btn.anchorMin.x, 0.0001f);
                Assert.AreEqual(cellNorm.yMin, btn.anchorMin.y, 0.0001f);
                Assert.AreEqual(cellNorm.xMax, btn.anchorMax.x, 0.0001f);
                Assert.AreEqual(cellNorm.yMax, btn.anchorMax.y, 0.0001f);
                Assert.AreEqual(38f, btn.rect.width, 0.2f);
                Assert.AreEqual(51f, btn.rect.height, 0.2f);
            }

            for (int i = 0; i < 18; i++)
            {
                Rect specialNorm = V3WallGridGraphic.SpecialCell(i);
                var btn = (RectTransform)view.transform.Find("V3WallPanel/WallSpecial_" + i);
                Assert.AreEqual(specialNorm.xMin, btn.anchorMin.x, 0.0001f);
                Assert.AreEqual(specialNorm.yMin, btn.anchorMin.y, 0.0001f);
                Assert.AreEqual(specialNorm.xMax, btn.anchorMax.x, 0.0001f);
                Assert.AreEqual(specialNorm.yMax, btn.anchorMax.y, 0.0001f);
            }
        }

        [Test]
        public void WallPreviewFollowsDealerViewerAndCurrentActor()
        {
            string[] names = { "本家", "下家", "对家", "上家" };
            for (int viewer = 0; viewer < 4; viewer++)
            for (int dealer = 0; dealer < 4; dealer++)
            for (int actor = 0; actor < 4; actor++)
            foreach (var phase in new[] { PlayerGamePhase.Draw, PlayerGamePhase.Discard,
                PlayerGamePhase.CheatWindow, PlayerGamePhase.ResponseWindow, PlayerGamePhase.KanDraw, PlayerGamePhase.ChankanWindow })
            {
                var state = PlayerTableV3Mapper.Map(CreateView(viewer, PlayerTableRole.Player, true,
                    "r-order", new uint[] { 0, 1 }, phase: phase, dealer: dealer, actor: actor));
                bool draw = phase == PlayerGamePhase.Draw;
                StringAssert.StartsWith(draw ? "当前待摸" : "预计先摸", state.WallDrawHint);
                for (int row = 0; row < 4; row++)
                {
                    int seat = (actor + (draw ? 0 : 1) + row) % 4;
                    string name = names[(seat + 4 - viewer) % 4];
                    char wind = "东南西北"[(seat + 4 - dealer) % 4];
                    Assert.AreEqual($"{name}（{wind}）", state.WallRowLabel(row));
                }
            }
            var unknown = PlayerTableV3Mapper.Map(CreateView(0, PlayerTableRole.Player, true,
                "r-unknown", new uint[] { 0, 1 }, phase: PlayerGamePhase.Unknown));
            Assert.AreEqual("第1位", unknown.WallRowLabel(0));
            Assert.AreEqual("第4位", unknown.WallRowLabel(3));
        }

        [Test]
        public void WallOrderLabelsDistinguishProjectedDrawsAndPreserveLastPageHoles()
        {
            V3TableView view = CreateV3View(out _, out _, out _);
            var wall = new PlayerLocalWallPositions(10, 62, new uint[] { 10, 12, 13, 60 }, 1, 2);

            PlayerTableViewState discardView = CreateView(0, PlayerTableRole.Player, true, "r-neutral", new uint[] { 0, 1 }, 8,
                wall: wall, phase: PlayerGamePhase.Discard);
            V3TableRenderState projectedState = PlayerTableV3Mapper.Map(discardView);
            Assert.AreEqual(-1, projectedState.WallNextDrawSeat);
            view.ApplyState(projectedState);
            view.ToggleWall();
            Assert.AreEqual("1", view.transform.Find("V3WallPanel/WallRowBadge_0").GetComponent<TextMeshProUGUI>().text);
            Assert.AreEqual("下家（南）", view.transform.Find("V3WallPanel/WallRowName_0").GetComponent<TextMeshProUGUI>().text);
            Assert.AreEqual("本家（东）", view.transform.Find("V3WallPanel/WallRowName_3").GetComponent<TextMeshProUGUI>().text);
            Assert.IsFalse(view.transform.Find("V3WallPanel/WallCell_1").gameObject.activeSelf, "Hole at slot 11 must remain inactive.");

            // Flip to page 2 (4 remaining of 52 span -> col 0 only)
            view.transform.Find("V3WallPanel/WallNext").GetComponent<Button>().onClick.Invoke();
            Assert.AreEqual("2 / 2", view.transform.Find("V3WallPanel/WallPage/Label").GetComponent<TextMeshProUGUI>().text);
            Assert.IsTrue(view.transform.Find("V3WallPanel/WallTurnHeader_0").gameObject.activeSelf);
            Assert.IsFalse(view.transform.Find("V3WallPanel/WallTurnHeader_1").gameObject.activeSelf);
            Assert.IsTrue(view.transform.Find("V3WallPanel/WallCell_2").gameObject.activeSelf);
            Assert.IsFalse(view.transform.Find("V3WallPanel/WallCell_3").gameObject.activeSelf);

            PlayerTableViewState drawView = CreateView(0, PlayerTableRole.Player, true, "r-draw", new uint[] { 0, 1 }, 8,
                wall: wall, phase: PlayerGamePhase.Draw);
            V3TableRenderState confirmedDrawState = PlayerTableV3Mapper.Map(drawView);
            Assert.AreEqual(0, confirmedDrawState.WallNextDrawSeat);
            view.ApplyState(confirmedDrawState);
            Assert.AreEqual("1", view.transform.Find("V3WallPanel/WallRowBadge_0").GetComponent<TextMeshProUGUI>().text);
            Assert.AreEqual("本家（东）", view.transform.Find("V3WallPanel/WallRowName_0").GetComponent<TextMeshProUGUI>().text);
            Assert.AreEqual("下家（南）", view.transform.Find("V3WallPanel/WallRowName_1").GetComponent<TextMeshProUGUI>().text);
        }

        [Test]
        public void PlayerTableV3Mapper_EntityIdTracking_DisambiguatesSameFaceCopiesAndRedFives()
        {
            // Entity 0 = 1m (copy A), Entity 1 = 1m (copy B), Entity 16 = 5m (normal), Entity 19 = 5m red five
            var closed = new uint[] { 0u, 1u, 16u, 19u, 24u, 28u, 32u, 36u, 40u, 44u, 48u, 52u, 56u };
            var markTiles = new[]
            {
                new PlayerMarkedTileState(0u, "OWN_HAND", 0, 0),
                new PlayerMarkedTileState(19u, "OWN_HAND", 0, 0),
                new PlayerMarkedTileState(4u, "DISCARD", 1, 0),
                new PlayerMarkedTileState(9u, "NOT_VISIBLE", 2, 0) // Must never leak even if crafted with a seat.
            };
            var view = CreateView(
                ownSeat: 0,
                role: PlayerTableRole.Player,
                authorized: true,
                roundId: "r-entity-disambig",
                closedTiles: closed,
                drawnTile: 8u,
                seat1Discards: new[]
                {
                    new PlayerDiscardState(4u, 1, false, false), // 2m entity 4 (marked at index 0)
                    new PlayerDiscardState(5u, 2, false, false)  // 2m entity 5 (unmarked same face at index 1)
                },
                markGroups: new[]
                {
                    new PlayerTileMarkGroupState("g1", markTiles, "r-entity-disambig", 0, 2)
                });

            V3TableRenderState state = PlayerTableV3Mapper.Map(view);

            Assert.IsTrue(state.HandMarked[0], "Marked entity 0 (1m) should be marked.");
            Assert.IsFalse(state.HandMarked[1], "Unmarked copy entity 1 (1m) must NOT inherit mark by face type.");
            Assert.IsFalse(state.HandMarked[2], "Normal 5m entity 16 must NOT be marked when only red five 19 is marked.");
            Assert.IsTrue(state.HandMarked[3], "Red five entity 19 (5m red) must be marked.");

            // Seat 1 is screen seat 3 (Right: (0 - 1 + 4) % 4 = 3).
            V3PublicSeat rightSeat = state.Public[3];
            Assert.AreEqual(2, rightSeat.RiverMarked.Count);
            Assert.IsTrue(rightSeat.RiverMarked[0], "Discard entity 4 at riverPosition 0 must be marked.");
            Assert.IsFalse(rightSeat.RiverMarked[1], "Unmarked copy entity 5 at riverPosition 1 must NOT be marked.");

            // Screen seat 2 (Top = absolute seat 2) must NOT leak NOT_VISIBLE entity 9.
            Assert.AreEqual(0, state.Public[2].KnownHandTileIds.Count);
            for (int i = 0; i < state.Public[2].KnownHandSlotFaces.Count; i++)
            {
                Assert.AreEqual(-1, state.Public[2].KnownHandSlotFaces[i]);
            }
        }

        [Test]
        public void PlayerTableV3Mapper_ExposedMeld_DoraIndicator_SleeveTiles_And_P32aEmptyAreaFallback()
        {
            // Mark entity 12 (4m in AddedKan 4th tile), entity 72 (dora indicator), entity 88 (own sleeve), and entity 2 (own closed).
            var markTiles = new[]
            {
                new PlayerMarkedTileState(12u, "EXPOSED_MELD", 3, 0),
                new PlayerMarkedTileState(72u, "EXPOSED_INDICATOR", -1, 0),
                new PlayerMarkedTileState(88u, "", -1, 0), // P3.2a unannotated visible-only fallback
                new PlayerMarkedTileState(2u, "", -1, 0)
            };
            var seat3Melds = new[]
            {
                new PlayerMeldState(PlayerMeldKind.AddedKan, new uint[] { 13u, 14u, 15u, 12u }, calledTileId: 13u, fromSeat: 0, isPlaceholder: false)
            };

            var view = CreateView(
                ownSeat: 0,
                role: PlayerTableRole.Player,
                authorized: true,
                roundId: "r-areas",
                closedTiles: new uint[] { 2u, 3u, 20u, 21u, 22u, 23u, 24u, 25u, 26u, 27u },
                drawnTile: 28u,
                sleeveTiles: new uint[] { 88u, 91u },
                doraIndicators: new uint[] { 72u },
                seat3Melds: seat3Melds,
                markGroups: new[]
                {
                    new PlayerTileMarkGroupState("g1", markTiles, "r-areas", 0, 2)
                });

            V3TableRenderState state = PlayerTableV3Mapper.Map(view);

            Assert.AreEqual(1, state.DoraIndicatorsMarked.Count);
            Assert.IsTrue(state.DoraIndicatorsMarked[0], "EXPOSED_INDICATOR must highlight marked indicator entity.");

            // Abs seat 3 -> screen seat 1 (Left).
            V3PublicSeat leftSeat = state.Public[1];
            Assert.AreEqual(1, leftSeat.Groups.Count);
            Assert.IsTrue(leftSeat.Groups[0].Added);
            Assert.IsTrue(leftSeat.Groups[0].AddedMarked, "Stacked AddedKan entity 12 must be marked.");
            for (int k = 0; k < leftSeat.Groups[0].Marked.Length; k++)
            {
                Assert.IsFalse(leftSeat.Groups[0].Marked[k], "Unmarked copies 13/14/15 in meld must remain unmarked.");
            }

            // Own sleeve pocket populated separately from ClosedTiles, tracking entity 88 mark.
            Assert.AreEqual(2, state.SleeveTiles.Count);
            Assert.AreEqual(91u, state.SleeveTileIds[1]);
            Assert.IsTrue(state.SleeveTileMarked[0], "Marked entity 88 in Own.SleeveTiles must remain marked.");
            Assert.IsFalse(state.SleeveTileMarked[1]);
            Assert.IsTrue(state.HandMarked[0]);
            Assert.IsFalse(state.HandMarked[1], "Unmarked copy 3 (1m) must remain unmarked under empty-Area fallback.");
        }

        [Test]
        public void V3OpponentMarkSlotTracker_StableNonJumpingReclaimAndRoundClear()
        {
            var tracker = new V3OpponentMarkSlotTracker();
            tracker.BeginSnapshot(isPrivateAuthorized: true, viewerSeat: 0, roundId: "r1");

            var slotFaces = new List<int>();
            var knownIds = new List<uint>();

            // Frame 1: 13 tiles, no split draw, two entities (including identical face 0u and 1u).
            tracker.AssignSlots(1, 13, false, new uint[] { 0u, 1u }, slotFaces, knownIds);
            Assert.AreEqual(13, slotFaces.Count);
            Assert.AreEqual(2, knownIds.Count);
            int slot0 = slotFaces.IndexOf(0);
            int slot1 = slotFaces.LastIndexOf(0);
            Assert.GreaterOrEqual(slot0, 0);
            Assert.GreaterOrEqual(slot1, 0);
            Assert.AreNotEqual(slot0, slot1, "Same-face distinct entities must occupy distinct slots.");

            // Frame 2: opponent draws 14th tile (SplitDraw = true). Existing slots must not jump AND draw slot 13 stays hidden (-1).
            var slotFacesDraw = new List<int>();
            var knownIdsDraw = new List<uint>();
            tracker.AssignSlots(1, 14, true, new uint[] { 0u, 1u }, slotFacesDraw, knownIdsDraw);
            Assert.AreEqual(14, slotFacesDraw.Count);
            Assert.AreEqual(0, slotFacesDraw[slot0], "Slot for entity 0 must remain stable across draw.");
            Assert.AreEqual(0, slotFacesDraw[slot1], "Slot for entity 1 must remain stable across draw.");
            Assert.AreEqual(-1, slotFacesDraw[13], "Separated draw slot must not leak draw hint when other slots exist.");

            // Frame 3: entity 0 discarded; entity 1 stays at exact slot1; hand shrinks after pon to count=4.
            var slotFacesAfterDiscard = new List<int>();
            var knownIdsAfterDiscard = new List<uint>();
            tracker.AssignSlots(1, 13, false, new uint[] { 1u }, slotFacesAfterDiscard, knownIdsAfterDiscard);
            Assert.AreEqual(0, slotFacesAfterDiscard[slot1]);
            Assert.AreEqual(-1, slotFacesAfterDiscard[slot0]);

            // Shrink hand count to 2 so an out-of-range slot reclaims cleanly into 0..1.
            tracker.AssignSlots(1, 2, false, new uint[] { 1u }, slotFacesAfterDiscard, knownIdsAfterDiscard);
            Assert.AreEqual(2, slotFacesAfterDiscard.Count);
            Assert.IsTrue(slotFacesAfterDiscard[0] == 0 || slotFacesAfterDiscard[1] == 0);

            // Round change clears everything cleanly.
            tracker.BeginSnapshot(isPrivateAuthorized: true, viewerSeat: 0, roundId: "r2");
            tracker.AssignSlots(1, 13, false, Array.Empty<uint>(), slotFacesAfterDiscard, knownIdsAfterDiscard);
            Assert.AreEqual(0, slotFacesAfterDiscard.Count);
            Assert.AreEqual(0, knownIdsAfterDiscard.Count);
        }

        [Test]
        public void PlayerTableV3Mapper_SpectatorOrUnauthorized_NeverLeaksMarksOrSleeve()
        {
            var markTiles = new[]
            {
                new PlayerMarkedTileState(0u, "OWN_HAND", 0, 0),
                new PlayerMarkedTileState(19u, "OPPONENT_HAND", 1, 0),
                new PlayerMarkedTileState(4u, "DISCARD", 2, 0),
                new PlayerMarkedTileState(72u, "EXPOSED_INDICATOR", -1, 0)
            };
            var spectatorView = CreateView(
                ownSeat: 0,
                role: PlayerTableRole.Spectator,
                authorized: false,
                roundId: "r-spec",
                closedTiles: new uint[] { 0u, 8u },
                drawnTile: 12u,
                sleeveTiles: new uint[] { 91u },
                doraIndicators: new uint[] { 72u },
                seat1Discards: new[] { new PlayerDiscardState(4u, 1, false, false) },
                markGroups: new[] { new PlayerTileMarkGroupState("g1", markTiles, "r-spec", 0, 2) });

            V3TableRenderState state = PlayerTableV3Mapper.Map(spectatorView);
            Assert.IsFalse(state.IsPrivateAuthorized);
            Assert.AreEqual(0, state.Hand.Count);
            Assert.AreEqual(0, state.SleeveTiles.Count);
            for (int s = 0; s < 4; s++)
            {
                Assert.AreEqual(0, state.Public[s].KnownHandTileIds.Count);
                Assert.AreEqual(0, state.Public[s].KnownHandSlotFaces.Count);
                foreach (bool rm in state.Public[s].RiverMarked)
                {
                    Assert.IsFalse(rm);
                }
            }
            Assert.AreEqual(1, state.DoraIndicatorsMarked.Count);
            Assert.IsFalse(state.DoraIndicatorsMarked[0]);
        }

        [Test]
        public void V3TableGraphic_OpponentFlippedFaces_LeftTopRight_NonMirroredAndNoSweepLeakAcrossSkins()
        {
            foreach (bool persp in new[] { false, true })
            {
                for (int i = 0; i < 13; i++)
                {
                    // Left seat (1): i advances from 0..12
                    Assert.IsTrue(V3TableGraphic.TryComputeSideTileFaceQuad(1, i, persp, out Vector2 la, out Vector2 lb, out Vector2 lc, out Vector2 ld));
                    float crossL = (lb.x - la.x) * (ld.y - la.y) - (lb.y - la.y) * (ld.x - la.x);
                    Assert.Greater(crossL, 0f, $"Left seat slot {i} UV quad must remain positively oriented (non-mirrored).");

                    // Right seat (3): slot coord spans 13 down to 1
                    Assert.IsTrue(V3TableGraphic.TryComputeSideTileFaceQuad(3, i + 1f, persp, out Vector2 ra, out Vector2 rb, out Vector2 rc, out Vector2 rd));
                    float crossR = (rb.x - ra.x) * (rd.y - ra.y) - (rb.y - ra.y) * (rd.x - ra.x);
                    Assert.Greater(crossR, 0f, $"Right seat slot {i} UV quad must remain positively oriented (non-mirrored).");
                }
            }

            var go = new GameObject("V3Phase4GraphicTest", typeof(RectTransform), typeof(CanvasRenderer));
            _created.Add(go);
            var tex = new Texture2D(4, 4);
            _created.Add(tex);
            var graphic = go.AddComponent<V3TableGraphic>();
            graphic.InitTextureForTest(tex);
            graphic.RenderOwnHand = true;
            graphic.Model.HasBoardData = true;
            graphic.Model.IsPrivateAuthorized = true;
            graphic.Model.AuthorizedMarkedIds.UnionWith(new uint[] { 0, 19 });
            graphic.Model.DoraIndicators.Add(16); // 5m indicator -> shiny 5m

            for (int skin = 0; skin < 3; skin++)
            {
                graphic.Model.Skin.face = skin;
                graphic.Model.Skin.edge = skin;
                graphic.Model.Skin.back = skin;

                for (int s = 1; s <= 3; s++)
                {
                    var pub = graphic.Model.Public[s];
                    pub.Count = 13;
                    pub.SplitDraw = false;
                    pub.KnownHandSlotFaces.Clear();
                    pub.KnownHandTileIds.Clear();
                    for (int k = 0; k < 13; k++) pub.KnownHandSlotFaces.Add(-1);
                    pub.KnownHandSlotFaces[2] = 34; // Red 5m (same-dora face MUST NOT emit sweep quad inside hidden hand)
                    pub.KnownHandSlotFaces[7] = 0;
                    pub.KnownHandTileIds.Add(19u);
                    pub.KnownHandTileIds.Add(0u);
                }

                using var vh = new VertexHelper();
                PopulateMethod.Invoke(graphic, new object[] { vh });
                Assert.Greater(vh.currentVertCount, 0);
                Assert.AreEqual(6, graphic.LastOpponentMarkCount);
                Assert.AreEqual(0, graphic.LastSweepQuadCount,
                    $"Skin {skin}: hidden opponent tiles and dora indicators must NEVER leak dora sweep quads.");
            }
        }

        [Test]
        public void V3TableView_OpponentBubbleAndOwnSleeve_ToggleSwitchDismissAntiClickthroughAndResponsiveBounds()
        {
            V3TableView view = CreateV3View(out Canvas canvas, out RectTransform viewRt, out TMP_FontAsset? font);
            var dummyTex = new Texture2D(4, 4);
            _created.Add(dummyTex);
            view.Graphic!.InitTextureForTest(dummyTex);

            V3TableRenderState state = new V3TableRenderState
            {
                HasBoardData = true,
                IsPrivateAuthorized = true,
                ViewerSeat = 0,
                RoundName = "东一局",
                Remaining = 60
            };
            state.Hand.AddRange(new[] { 0, 1, 2, 3, 4 });
            state.HandMarked.AddRange(new[] { true, false, false, false, false });
            state.HandPreselected.AddRange(new[] { false, true, false, false, false });
            state.SleeveTiles.AddRange(new[] { 34, 35 });
            state.SleeveTileIds.AddRange(new uint[] { 19u, 91u });
            state.SleeveTileMarked.AddRange(new[] { true, false });

            // Left seat (1): 2 copies of 1m (entities 0 and 1) + 1 red 5m (entity 19). Top seat (2): entity 4. Right seat (3): none.
            state.Public[1].Count = 13;
            state.Public[1].Wind = 3;
            state.Public[1].KnownHandTileIds.AddRange(new uint[] { 0u, 1u, 19u });
            state.Public[1].KnownHandFaces.AddRange(new[] { 0, 0, 34 });
            for (int i = 0; i < 13; i++) state.Public[1].KnownHandSlotFaces.Add(i == 1 ? 0 : i == 4 ? 0 : i == 8 ? 34 : -1);

            state.Public[2].Count = 13;
            state.Public[2].Wind = 2;
            state.Public[2].KnownHandTileIds.Add(4u);
            state.Public[2].KnownHandFaces.Add(1);
            for (int i = 0; i < 13; i++) state.Public[2].KnownHandSlotFaces.Add(i == 3 ? 1 : -1);

            state.Public[3].Count = 13;
            state.Public[3].Wind = 1;

            view.ApplyState(state);

            // Own hand badges differentiate confirmed mark vs preselection, and both keep V3OwnTileMarkBadge active.
            GameObject slot0Badge = view.GetOwnSlotButton(0)!.transform.Find("V3OwnTileMarkBadge")!.gameObject;
            GameObject slot1Badge = view.GetOwnSlotButton(1)!.transform.Find("V3OwnTileMarkBadge")!.gameObject;
            Assert.IsTrue(slot0Badge.activeSelf);
            Assert.IsTrue(slot1Badge.activeSelf);
            if (font != null)
            {
                Assert.AreEqual("汗", slot0Badge.GetComponentInChildren<TextMeshProUGUI>()!.text);
                Assert.AreEqual("选", slot1Badge.GetComponentInChildren<TextMeshProUGUI>()!.text);
            }

            // Own sleeve pocket is separate, active, and non-discardable.
            Assert.IsNotNull(view.OwnSleevePocketRect);
            Assert.IsTrue(view.OwnSleevePocketRect!.gameObject.activeSelf);
            Assert.AreEqual(2, view.VisibleOwnSleeveTileCount);
            Assert.AreEqual(0, view.OwnSleevePocketRect.GetComponentsInChildren<Button>(true).Length,
                "Sleeve tiles must never expose discard buttons inside OwnSleevePocket.");

            // Unmarked Right seat anchor is inactive; Left and Top anchors are active.
            Assert.IsTrue(view.GetOpponentAnchorButton(1)!.gameObject.activeSelf);
            Assert.IsTrue(view.GetOpponentAnchorButton(2)!.gameObject.activeSelf);
            Assert.IsFalse(view.GetOpponentAnchorButton(3)!.gameObject.activeSelf);

            // Open Left bubble -> verify all 3 entities shown, anti-clickthrough raycastTarget enabled, backdrop enabled.
            view.OpenOpponentBubble(1);
            Assert.IsTrue(view.IsOpponentBubbleOpen);
            Assert.AreEqual(1, view.OpenOpponentBubbleSeat);
            Assert.AreEqual(3, view.VisibleOpponentBubbleTileCount);
            Assert.IsTrue(view.GetOpponentBubbleBackdropObject()!.activeSelf);
            Assert.IsTrue(view.GetOpponentBubbleObject()!.GetComponent<Image>().raycastTarget,
                "Bubble background must block click-through onto underlying tiles/felt.");

            // Clamp & non-overlap check across 4:3, 16:9, 21:9 sizes, including Title vs CloseButton & AnimationBanner clearance.
            var titleRt = view.GetOpponentBubbleObject()!.transform.Find("Title") as RectTransform;
            var closeRt = view.GetOpponentBubbleObject()!.transform.Find("V3OpponentBubbleCloseButton") as RectTransform;
            Assert.IsNotNull(titleRt);
            Assert.IsNotNull(closeRt);
            foreach (Vector2 res in new[] { new Vector2(1024f, 768f), new Vector2(1280f, 720f), new Vector2(2560f, 1080f) })
            {
                viewRt.sizeDelta = res;
                Canvas.ForceUpdateCanvases();
                view.OpenOpponentBubble(1);
                RectTransform bRt = view.OpponentBubbleRect!;
                Rect bRect = bRt.rect;
                Vector2 bMin = bRt.anchoredPosition + bRect.min;
                Vector2 bMax = bRt.anchoredPosition + bRect.max;
                Assert.GreaterOrEqual(bMin.x, -res.x * 0.5f);
                Assert.LessOrEqual(bMax.x, res.x * 0.5f);
                Assert.LessOrEqual(bMax.y, res.y * 0.5f);
                Assert.GreaterOrEqual(bMin.y, -res.y * 0.5f + 80f, $"Bubble must not cover own hand at bottom for {res}.");

                // AnimationBanner sits at (-285, 198, size 220x24) => y in [186, 210] in design canvas!
                if (res.y >= 700f)
                {
                    Assert.LessOrEqual(bMax.y, 180f, $"Left bubble top ({bMax.y}) must stay below AnimationBanner for {res}.");
                }

                // Title rect must never intersect CloseButton rect inside V3OpponentBubble.
                Assert.Less(titleRt!.anchoredPosition.x + titleRt.rect.xMax, bRect.width + closeRt!.anchoredPosition.x - closeRt.rect.width + 1f,
                    $"Bubble title overlaps close button for {res}.");
            }

            // Real EventSystem/GraphicRaycaster screen-point hit to switch from Left to Top (no onClick.Invoke shortcut).
            // Give the Canvas an explicit 1280x720 camera render target so EditMode batchmode has a valid pixelRect.
            var camRt = new RenderTexture(1280, 720, 0);
            _created.Add(camRt);
            var camGo = new GameObject("EditRaycastCam", typeof(Camera));
            _created.Add(camGo);
            var cam = camGo.GetComponent<Camera>();
            cam.orthographic = true;
            cam.targetTexture = camRt;
            canvas.renderMode = RenderMode.ScreenSpaceCamera;
            canvas.worldCamera = cam;
            canvas.planeDistance = 10f;
            viewRt.anchorMin = Vector2.zero;
            viewRt.anchorMax = Vector2.one;
            viewRt.offsetMin = Vector2.zero;
            viewRt.offsetMax = Vector2.zero;
            Canvas.ForceUpdateCanvases();
            cam.Render();
            Canvas.ForceUpdateCanvases();
            Assert.Greater(view.Graphic!.rectTransform.rect.width, 100f, $"Graphic rect width must be initialized, got {view.Graphic.rectTransform.rect}");
            Assert.IsTrue(view.Graphic.TryGetOpponentHandTableRect(2, out Rect topHandRect, padding: 0f));
            Vector2 topUv = new Vector2(
                Mathf.Clamp01(topHandRect.center.x / 1080f),
                Mathf.Clamp01(1f - topHandRect.center.y / 600f));
            Vector2 topLocal = new Vector2(
                Mathf.Lerp(view.Graphic.rectTransform.rect.xMin, view.Graphic.rectTransform.rect.xMax, topUv.x),
                Mathf.Lerp(view.Graphic.rectTransform.rect.yMin, view.Graphic.rectTransform.rect.yMax, topUv.y));
            Vector2 topScreenPt = RectTransformUtility.WorldToScreenPoint(cam, view.Graphic.rectTransform.TransformPoint(topLocal));
            Assert.IsTrue(view.Graphic.IsPointInsideOpponentAnchorScreenPoint(2, topScreenPt, cam),
                $"Expected screen point {topScreenPt} to fall inside V3OpponentAnchor_2.");
            var hitResults = new List<RaycastResult>();
            EventSystem activeEs = EventSystem.current != null ? EventSystem.current : UnityEngine.Object.FindFirstObjectByType<EventSystem>();
            Assert.IsNotNull(activeEs, "EventSystem must exist for EditMode raycast verification.");
            canvas.GetComponent<GraphicRaycaster>().Raycast(new PointerEventData(activeEs) { position = topScreenPt }, hitResults);
            Assert.Greater(hitResults.Count, 0, $"GraphicRaycaster returned 0 hits at {topScreenPt} (cam pixelRect={cam.pixelRect}, anchorActive={view.GetOpponentAnchorButton(2)?.gameObject.activeInHierarchy}).");
            Assert.AreEqual("V3OpponentAnchor_2", hitResults[0].gameObject.name,
                $"Screen point on Top standing hand must hit V3OpponentAnchor_2, got {hitResults[0].gameObject.name}");
            ExecuteEvents.Execute(hitResults[0].gameObject, new PointerEventData(activeEs) { position = topScreenPt }, ExecuteEvents.pointerClickHandler);
            Assert.AreEqual(2, view.OpenOpponentBubbleSeat);
            Assert.AreEqual(1, view.VisibleOpponentBubbleTileCount);

            // Area-aware TileTextHelper.IsOwnHandMarked must reject NOT_VISIBLE, DISCARD, OPPONENT_HAND on own hand!
            var areaGroup = new PlayerTileMarkGroupState(
                "g-area",
                new[]
                {
                    new PlayerMarkedTileState(10u, "NOT_VISIBLE", -1, 0),
                    new PlayerMarkedTileState(11u, "DISCARD", 0, 0),
                    new PlayerMarkedTileState(12u, "OPPONENT_HAND", 1, 0),
                    new PlayerMarkedTileState(13u, "OWN_HAND", 0, 0)
                },
                "r1",
                1,
                3);
            var areaMarkState = new PlayerTileMarkState("r1", Array.Empty<uint>(), new[] { areaGroup });
            Assert.IsFalse(TileTextHelper.IsOwnHandMarked(areaMarkState, 10u, 0));
            Assert.IsFalse(TileTextHelper.IsOwnHandMarked(areaMarkState, 11u, 0));
            Assert.IsFalse(TileTextHelper.IsOwnHandMarked(areaMarkState, 12u, 0));
            Assert.IsTrue(TileTextHelper.IsOwnHandMarked(areaMarkState, 13u, 0));

            // Backdrop click closes bubble cleanly.
            view.GetOpponentBubbleBackdropObject()!.GetComponent<Button>().onClick.Invoke();
            Assert.IsFalse(view.IsOpponentBubbleOpen);
            Assert.IsFalse(view.GetOpponentBubbleBackdropObject()!.activeSelf);

            // Toggle on & snapshotting empty marks auto-closes bubble.
            view.ToggleOpponentBubble(1);
            Assert.IsTrue(view.IsOpponentBubbleOpen);
            state.Public[1].KnownHandTileIds.Clear();
            state.Public[1].KnownHandFaces.Clear();
            state.Public[1].KnownHandSlotFaces.Clear();
            view.ApplyState(state);
            Assert.IsFalse(view.IsOpponentBubbleOpen, "Bubble must auto-close when open opponent loses all marks.");

            // Unmark sleeve -> pocket hides cleanly.
            state.SleeveTiles.Clear();
            state.SleeveTileIds.Clear();
            state.SleeveTileMarked.Clear();
            view.ApplyState(state);
            Assert.IsFalse(view.OwnSleevePocketRect.gameObject.activeSelf);
        }

        private V3TableView CreateV3View(out Canvas canvas, out RectTransform rt, out TMP_FontAsset? font)
        {
            var canvasGo = new GameObject("V3Phase4Canvas", typeof(RectTransform), typeof(Canvas), typeof(GraphicRaycaster));
            _created.Add(canvasGo);
            canvas = canvasGo.GetComponent<Canvas>();
            canvas.renderMode = RenderMode.ScreenSpaceOverlay;
            var esGo = new GameObject("EventSystem", typeof(EventSystem), typeof(StandaloneInputModule));
            _created.Add(esGo);

            var viewGo = new GameObject("V3View", typeof(RectTransform));
            viewGo.transform.SetParent(canvasGo.transform, false);
            rt = (RectTransform)viewGo.transform;
            rt.anchorMin = rt.anchorMax = new Vector2(0.5f, 0.5f);
            rt.sizeDelta = new Vector2(1080f, 600f);

            var view = viewGo.AddComponent<V3TableView>();
            V3TableResources resources = V3TableThemeLoader.Load();
            font = UnityEditor.AssetDatabase.LoadAssetAtPath<TMP_FontAsset>("Assets/Art/UI/Fonts/NotoSansSC-Regular SDF.asset");
            view.Initialize(resources, font, renderOwnHand: true);
            return view;
        }

        private static PlayerTableViewState CreateView(
            int ownSeat,
            PlayerTableRole role,
            bool authorized,
            string roundId,
            IReadOnlyList<uint> closedTiles,
            uint? drawnTile = null,
            IReadOnlyList<uint>? sleeveTiles = null,
            IReadOnlyList<uint>? doraIndicators = null,
            IReadOnlyList<PlayerDiscardState>? seat1Discards = null,
            IReadOnlyList<PlayerMeldState>? seat3Melds = null,
            IReadOnlyList<PlayerTileMarkGroupState>? markGroups = null,
            PlayerLocalWallPositions? wall = null,
            PlayerBeamSwapState? beam = null,
            PlayerGamePhase phase = PlayerGamePhase.Discard, int dealer = 0, int? actor = null)
        {
            var identity = new PlayerTableIdentity(
                generation: 1,
                sessionId: "s1",
                roomId: "room1",
                roundId: roundId,
                role: role,
                seat: ownSeat,
                connectionEpoch: 1,
                ownerEpoch: 1,
                bindingEpoch: 1,
                stateVersion: 1,
                eventSeq: 1,
                streamVersion: 1,
                projectionSeq: 1,
                isPrivateAuthorized: authorized,
                scopeId: "scope1");

            var scores = new[]
            {
                new PlayerTableScore(0, 25000),
                new PlayerTableScore(1, 25000),
                new PlayerTableScore(2, 25000),
                new PlayerTableScore(3, 25000)
            };
            var board = new PlayerBoardState(
                hasData: true,
                phase: phase,
                roundWind: 0,
                roundNumber: 0,
                honba: 0,
                riichiSticks: 0,
                dealerSeat: dealer,
                currentSeat: actor ?? ownSeat,
                wallRemaining: 60,
                doraIndicators: doraIndicators ?? Array.Empty<uint>(),
                scores: scores,
                lastDiscard: null,
                paused: false,
                sessionFinished: false,
                finishReason: string.Empty,
                finalScores: Array.Empty<PlayerTableScore>(),
                rankings: Array.Empty<int>(),
                settlementRoundId: string.Empty);

            var seats = new[]
            {
                new PlayerSeatState(0, true, (uint)(closedTiles.Count + (drawnTile.HasValue ? 1 : 0)), false, Array.Empty<PlayerDiscardState>(), Array.Empty<PlayerMeldState>(), false),
                new PlayerSeatState(1, true, 13u, false, seat1Discards ?? Array.Empty<PlayerDiscardState>(), Array.Empty<PlayerMeldState>(), false),
                new PlayerSeatState(2, true, 13u, false, Array.Empty<PlayerDiscardState>(), Array.Empty<PlayerMeldState>(), false),
                new PlayerSeatState(3, true, 10u, false, Array.Empty<PlayerDiscardState>(), seat3Melds ?? Array.Empty<PlayerMeldState>(), false)
            };

            PlayerTileMarkState? markState = markGroups != null
                ? new PlayerTileMarkState(roundId, Array.Empty<uint>(), markGroups)
                : null;
            var cheat = new PlayerCheatState(
                roundId: roundId,
                cheatPoints: 100,
                ledger: Array.Empty<PlayerCheatLedgerEntryState>(),
                tileMark: markState,
                immediateSleeveBloom: null,
                offTurnSleeveBloom: null,
                sleeveBloomReservation: null,
                beamSwap: beam,
                preparation: null,
                windowId: string.Empty);

            var own = new PlayerOwnState(
                seat: ownSeat,
                roundId: roundId,
                closedTiles: closedTiles,
                drawnTileId: drawnTile,
                sleeveTiles: sleeveTiles ?? Array.Empty<uint>(),
                discardHistory: Array.Empty<uint>(),
                furiten: false,
                decision: null,
                advisoryLegalActions: Array.Empty<PlayerLegalActionState>(),
                cheat: cheat,
                control: new PlayerControlState(1, false, 1),
                localWallPositions: wall);

            return new PlayerTableViewState(
                identity,
                TableConnectionState.Ready,
                board,
                seats,
                own,
                Array.Empty<PlayerClockState>(),
                false,
                Array.Empty<string>());
        }

        [Test]
        public void LocalLiteRunContext_MotionMode_PersistsUntilReset()
        {
            LocalLiteRunContext.ResetForTest();
            Assert.AreEqual(V3MotionMode.Normal, LocalLiteRunContext.MotionMode);
            LocalLiteRunContext.MotionMode = V3MotionMode.Off;
            Assert.AreEqual(V3MotionMode.Off, LocalLiteRunContext.MotionMode);
            LocalLiteRunContext.MotionMode = V3MotionMode.Reduced;
            Assert.AreEqual(V3MotionMode.Reduced, LocalLiteRunContext.MotionMode);
            LocalLiteRunContext.ResetForTest();
            Assert.AreEqual(V3MotionMode.Normal, LocalLiteRunContext.MotionMode);
        }

        [Test]
        public void LocalLiteRunContext_ApplyCliMotionModeOnce_PreservesManualOverrideAcrossContinuation()
        {
            LocalLiteRunContext.ResetForTest();
            LocalLiteRunContext.ApplyCliMotionModeOnce(new[] { "Mahjong.exe", "--v3-motion-off" });
            Assert.AreEqual(V3MotionMode.Off, LocalLiteRunContext.MotionMode);

            // Player manually presses M mid-round to re-enable Normal motion
            LocalLiteRunContext.MotionMode = V3MotionMode.Normal;
            LocalLiteRunContext.MarkMotionModeOverridden();

            // Re-entering TablePresenter.Start() on Settlement continuation must NOT overwrite manual mode back to Off
            LocalLiteRunContext.ApplyCliMotionModeOnce(new[] { "Mahjong.exe", "--v3-motion-off" });
            Assert.AreEqual(V3MotionMode.Normal, LocalLiteRunContext.MotionMode);

            LocalLiteRunContext.ResetForTest();
            LocalLiteRunContext.ApplyCliMotionModeOnce(new[] { "Mahjong.exe", "--v3-motion-reduced" });
            Assert.AreEqual(V3MotionMode.Reduced, LocalLiteRunContext.MotionMode);
            LocalLiteRunContext.ResetForTest();
        }

        [Test]
        public void ConfirmedShoutsUseDistinctArtworkAndClearBetweenCalls()
        {
            V3TableView view = CreateV3View(out Canvas canvas, out _, out _);
            try
            {
                view.ApplyState(new V3TableRenderState { HasBoardData = true, IsPrivateAuthorized = true });
                var art = view.transform.Find("V3ConfirmedDeclaration")!.GetComponent<RawImage>();
                var hint = view.transform.Find("V3ConfirmedCallHint")!.GetComponent<TMP_Text>();
                var regions = new HashSet<Rect>();
                ulong sequence = 0;
                foreach (V3DeclarationEffect kind in Enum.GetValues(typeof(V3DeclarationEffect)))
                {
                    Assert.IsTrue(view.BeginConfirmedDeclaration(kind, ++sequence, 0, 1));
                    Assert.IsTrue(art.enabled);
                    Assert.IsFalse(art.raycastTarget);
                    Assert.IsNotNull(art.texture);
                    bool win = kind == V3DeclarationEffect.Tsumo || kind == V3DeclarationEffect.Ron;
                    Assert.AreEqual(win ? "WinShouts" : "Shouts", art.texture.name);
                    Assert.IsTrue(regions.Add(art.uvRect), kind.ToString());
                    Assert.IsTrue(art.uvRect.xMin >= 0 && art.uvRect.yMin >= 0 &&
                                  art.uvRect.xMax <= 1 && art.uvRect.yMax <= 1);
                    Assert.IsTrue(!hint.gameObject.activeSelf || hint.color.a == 0f);
                    view.CancelDeclarations();
                    Assert.IsFalse(art.enabled);
                }
                Assert.AreEqual(6, regions.Count);
            }
            finally { UnityEngine.Object.DestroyImmediate(canvas.gameObject); }
        }

        [Test]
        public void V3TableView_CancelDeclarations_HidesActiveHintAndArt()
        {
            V3TableView view = CreateV3View(out Canvas canvas, out _, out _);
            try
            {
                view.ApplyState(new V3TableRenderState { HasBoardData = true, IsPrivateAuthorized = true });
                Assert.IsTrue(view.BeginConfirmedDeclaration(V3DeclarationEffect.Pon, 10, 0, 1));
                Assert.IsTrue(view.BeginConfirmedDeclaration(V3DeclarationEffect.Riichi, 11, 0, 1));
                var hint = view.transform.Find("V3ConfirmedCallHint")!.GetComponent<TMPro.TextMeshProUGUI>();
                var art = view.transform.Find("V3ConfirmedDeclaration")!.GetComponent<RawImage>();
                Assert.IsTrue(hint.gameObject.activeSelf);

                view.CancelDeclarations();
                Assert.IsFalse(hint.gameObject.activeSelf);
                Assert.IsFalse(art.enabled);
                // Non-reset cancellation preserves coordinate monotonicity to prevent replay
                Assert.IsFalse(view.BeginConfirmedDeclaration(V3DeclarationEffect.Riichi, 11, 0, 1));
                // Resetting coordinate on auth loss allows fresh declaration in new authorization
                view.CancelDeclarations(resetCoordinate: true);
                Assert.IsTrue(view.BeginConfirmedDeclaration(V3DeclarationEffect.Pon, 10, 0, 1));
            }
            finally
            {
                UnityEngine.Object.DestroyImmediate(canvas.gameObject);
            }
        }

        [Test]
        public void LocalLiteFrameDiagnostics_DefaultOffAndRejectsInvalidArgsNonLiteAndNonWindows()
        {
            LocalLiteRunContext.ResetForTest();
            int prevRate = Application.targetFrameRate;
            int prevVsync = QualitySettings.vSyncCount;
            string root = Path.GetFullPath("build/diag-neg-" + Guid.NewGuid().ToString("N"));
            try
            {
                string diagPath = Path.Combine(root, "logs", "frame-diag.json");

                Assert.IsFalse(LocalLiteFrameDiagnostics.ConfigureFromCli(
                    new[] { "Mahjong.exe" }, true, RuntimePlatform.WindowsPlayer, root));
                Assert.IsFalse(LocalLiteFrameDiagnostics.Enabled);

                foreach (string bad in new[]
                {
                    "--v3-diag-fps",
                    "--v3-diag-fps=",
                    "--v3-diag-fps=0",
                    "--v3-diag-fps=-30",
                    "--v3-diag-fps=45",
                    "--v3-diag-fps=144",
                    "--v3-diag-fps=abc"
                })
                {
                    Assert.IsFalse(LocalLiteFrameDiagnostics.ConfigureFromCli(
                        new[] { "Mahjong.exe", bad }, true, RuntimePlatform.WindowsPlayer, root), bad);
                    Assert.IsFalse(LocalLiteFrameDiagnostics.Enabled);
                    Assert.AreEqual(0, LocalLiteFrameDiagnostics.TargetFps);
                }

                // Conflicting multiple flags must stay off
                Assert.IsFalse(LocalLiteFrameDiagnostics.ConfigureFromCli(
                    new[] { "Mahjong.exe", "--v3-diag-fps=30", "--v3-diag-fps=60" },
                    true, RuntimePlatform.WindowsPlayer, root));
                Assert.IsFalse(LocalLiteFrameDiagnostics.Enabled);

                // Non-Lite must stay off
                Assert.IsFalse(LocalLiteFrameDiagnostics.ConfigureFromCli(
                    new[] { "Mahjong.exe", "--v3-diag-fps=60" },
                    false, RuntimePlatform.WindowsPlayer, root));
                Assert.IsFalse(LocalLiteFrameDiagnostics.Enabled);

                // Non-Windows and Editor platforms must stay off
                foreach (RuntimePlatform plat in new[]
                {
                    RuntimePlatform.Android,
                    RuntimePlatform.OSXPlayer,
                    RuntimePlatform.LinuxPlayer,
                    RuntimePlatform.WindowsEditor
                })
                {
                    Assert.IsFalse(LocalLiteFrameDiagnostics.ConfigureFromCli(
                        new[] { "Mahjong.exe", "--v3-diag-fps=60" },
                        true, plat, root), plat.ToString());
                    Assert.IsFalse(LocalLiteFrameDiagnostics.Enabled);
                }

                Assert.AreEqual(prevRate, Application.targetFrameRate);
                Assert.AreEqual(prevVsync, QualitySettings.vSyncCount);
                Assert.IsFalse(File.Exists(diagPath));
            }
            finally
            {
                LocalLiteFrameDiagnostics.ResetForTest();
                Application.targetFrameRate = prevRate;
                QualitySettings.vSyncCount = prevVsync;
                if (Directory.Exists(root)) Directory.Delete(root, true);
            }
        }

        [TestCase(30)]
        [TestCase(60)]
        public void LocalLiteFrameDiagnostics_WindowsLocalLiteEnablesTargetFpsAndAvoidsPerFrameDiskIo(int targetFps)
        {
            LocalLiteRunContext.ResetForTest();
            int prevRate = Application.targetFrameRate;
            int prevVsync = QualitySettings.vSyncCount;
            float prevScale = Time.timeScale;
            float prevFixedDelta = Time.fixedDeltaTime;
            string root = Path.GetFullPath("build/diag-pos-" + Guid.NewGuid().ToString("N"));
            try
            {
                bool ok = LocalLiteFrameDiagnostics.ConfigureFromCli(
                    new[] { "Mahjong.exe", "--v3-diag-fps=" + targetFps },
                    true,
                    RuntimePlatform.WindowsPlayer,
                    root,
                    applyFrameRate: true);
                Assert.IsTrue(ok);
                Assert.IsTrue(LocalLiteFrameDiagnostics.Enabled);
                Assert.AreEqual(targetFps, LocalLiteFrameDiagnostics.TargetFps);
                Assert.AreEqual(0, QualitySettings.vSyncCount);
                Assert.AreEqual(targetFps, Application.targetFrameRate);
                Assert.AreEqual(prevScale, Time.timeScale);
                Assert.AreEqual(prevFixedDelta, Time.fixedDeltaTime);

                double step = 1.0 / targetFps;
                double t = 10.0;
                int frame = 1;
                string[] stages = { "boot", "menu", "table", "settlement", "table_secret:invalid" };
                for (int s = 0; s < stages.Length; s++)
                {
                    for (int k = 0; k < 20; k++)
                    {
                        LocalLiteFrameDiagnostics.RecordFrame(frame++, t, stages[s]);
                        t += step;
                    }
                    // Recording frames in memory must never trigger per-frame disk writes.
                    Assert.AreEqual(0, LocalLiteFrameDiagnostics.DiskWrites);
                }

                Assert.IsFalse(File.Exists(LocalLiteFrameDiagnostics.OutputPath));
                Assert.IsTrue(LocalLiteFrameDiagnostics.Flush(isFinal: true));
                Assert.AreEqual(1, LocalLiteFrameDiagnostics.DiskWrites);
                Assert.IsTrue(File.Exists(LocalLiteFrameDiagnostics.OutputPath));

                var summary = LocalLiteFrameDiagnostics.BuildSummary(finalized: true);
                Assert.IsNotNull(summary);
                Assert.AreEqual(targetFps, summary!.targetFps);
                Assert.AreEqual(99, summary.intervalCount);
                Assert.That(summary.avgFps, Is.EqualTo(targetFps).Within(0.05));
                Assert.AreEqual(5, summary.stages.Length);
                Assert.AreEqual("table_secretinvalid", summary.stages[4].stage);

                string json = File.ReadAllText(LocalLiteFrameDiagnostics.OutputPath!);
                StringAssert.Contains("\"targetFps\": " + targetFps, json);
                StringAssert.DoesNotContain("hand", json.ToLowerInvariant());
                StringAssert.DoesNotContain("sleeve", json.ToLowerInvariant());
            }
            finally
            {
                LocalLiteFrameDiagnostics.ResetForTest();
                Assert.AreEqual(prevRate, Application.targetFrameRate);
                Assert.AreEqual(prevVsync, QualitySettings.vSyncCount);
                if (Directory.Exists(root)) Directory.Delete(root, true);
            }
        }
    }
}
