#nullable enable
using System;
using System.Collections.Generic;
using Mahjong.Client;
using Mahjong.Contracts;
using Mahjong.Contracts.Wire;
using Mahjong.Domain;
using Mahjong.Domain.Cheat;
using Mahjong.TableRuntime;
using Mahjong.Unity.Table;
using Mahjong.Unity.UI.Prototype;
using Mahjong.Unity.UI.Session;
using NUnit.Framework;
using TMPro;
using UnityEngine;
using UnityEngine.UI;
using ContractsRoundId = Mahjong.Contracts.RoundId;
using ContractsStreamCursor = Mahjong.Contracts.StreamCursor;
using ContractsStreamVersion = Mahjong.Contracts.StreamVersion;
using ContractsProjectionSeq = Mahjong.Contracts.ProjectionSeq;
using ContractsStateVersion = Mahjong.Contracts.StateVersion;
using ContractsSessionId = Mahjong.Contracts.SessionId;
using ContractsSessionVersion = Mahjong.Contracts.SessionVersion;
using ContractsEventSeq = Mahjong.Contracts.EventSeq;

namespace Mahjong.Unity.Tests.EditMode
{
    [TestFixture]
    public sealed class V3TablePhase1EditModeTests
    {
        [Test]
        public void LocalLiteRoundWind_UsesOneBasedAuthorityWithoutChangingSharedMapping()
        {
            Assert.AreEqual("东一局", PlayerTableV3Mapper.FormatLocalLiteRoundName(1, 0));
            Assert.AreEqual("南二局", PlayerTableV3Mapper.FormatLocalLiteRoundName(2, 1));
            Assert.AreEqual("西三局", PlayerTableV3Mapper.FormatLocalLiteRoundName(3, 2));
            Assert.AreEqual("北四局", PlayerTableV3Mapper.FormatLocalLiteRoundName(4, 3));
            Assert.AreEqual(string.Empty, PlayerTableV3Mapper.FormatLocalLiteRoundName(0, 0));
            Assert.AreEqual(string.Empty, PlayerTableV3Mapper.FormatLocalLiteRoundName(5, 0));
            Assert.AreEqual("南一局", PlayerTableV3Mapper.FormatRoundName(1, 0));
        }
        [Test]
        public void TileFaceMapper_MapsAll136EntitiesAndRedFivesMatchingDomain()
        {
            var hitFaces = new HashSet<int>();
            for (uint id = 0; id < 136; id++)
            {
                Assert.IsTrue(TileFaceMapper.TryToV3FaceIndex(id, out int faceIndex), $"Failed for tileId {id}");
                Assert.That(faceIndex, Is.InRange(0, TileFaceMapper.TileTypeCount - 1));
                hitFaces.Add(faceIndex);

                string? resourceName = TileFaceMapper.ToResourceName(id);
                Assert.IsNotNull(resourceName);
                Assert.AreEqual(V3FaceCatalog.OrderedResourceNames[faceIndex], resourceName);

                var domainTile = new TileId((int)id);
                string expectedPrefix = domainTile.Suit switch
                {
                    TileSuit.Man => "man",
                    TileSuit.Pin => "pin",
                    TileSuit.Sou => "sou",
                    TileSuit.Wind => "wind",
                    TileSuit.Dragon => "dragon",
                    _ => throw new InvalidOperationException()
                };
                string expectedName = expectedPrefix + domainTile.Rank + (domainTile.IsRedFive ? "r" : string.Empty);
                Assert.AreEqual(expectedName, resourceName, $"Mismatch at entity {id}");
            }

            Assert.AreEqual(37, hitFaces.Count, "All 37 face slots (34 types + 3 red fives) must be covered.");
            Assert.AreEqual(34, TileFaceMapper.ToV3FaceIndex(19u));
            Assert.AreEqual(35, TileFaceMapper.ToV3FaceIndex(91u));
            Assert.AreEqual(36, TileFaceMapper.ToV3FaceIndex(55u));
            Assert.AreEqual("man5r", TileFaceMapper.ToResourceName(19u));
            Assert.AreEqual("pin5r", TileFaceMapper.ToResourceName(91u));
            Assert.AreEqual("sou5r", TileFaceMapper.ToResourceName(55u));

            Assert.IsFalse(TileFaceMapper.TryToV3FaceIndex(136u, out int outOfRange));
            Assert.AreEqual(-1, outOfRange);
            Assert.IsNull(TileFaceMapper.ToResourceName(136u));
        }

        [Test]
        public void V3TableThemeLoader_LoadsFelt37FacesAndDefaultRenderParameters()
        {
            V3TableResources resources = V3TableThemeLoader.Load();
            Assert.IsNotNull(resources.FeltSprite, "V3 felt sprite must be loadable via Resources.");
            Assert.IsTrue(resources.HasAllFaceSprites, "All 37 tile face sprites must be loadable via Resources.");
            Assert.AreEqual(200, resources.Config.riverDepth);
            Assert.AreEqual(230, resources.Config.meldDepth);
            Assert.IsTrue(resources.Config.perspective);
            Assert.IsTrue(resources.DefaultAppearance.Valid());
            Assert.AreEqual(3, resources.DefaultAppearance.facePalette!.Length);
            Assert.AreEqual(3, resources.DefaultAppearance.edgePalette!.Length);
            Assert.AreEqual(3, resources.DefaultAppearance.backPalette!.Length);
        }

        [Test]
        public void V3TableGraphic_OwnStandingTopEdge_IsYellowBackAndWhitePlayerSide()
        {
            var root = new GameObject("V3StandingEdgeTest", typeof(RectTransform));
            var dummy = new Texture2D(1, 1);
            try
            {
                var graphic = root.AddComponent<V3TableGraphic>();
                graphic.rectTransform.sizeDelta = new Vector2(1080f, 600f);
                graphic.RenderOwnHand = true;
                graphic.Perspective = true;
                graphic.InitTextureForTest(dummy);
                graphic.Model.HasBoardData = true;
                graphic.Model.Hand.AddRange(new[] { 0, 1, 2, 9, 10, 11, 18, 19, 20, 27, 27, 31, 31 });
                graphic.Model.Drawn = 34;

                var populate = typeof(V3TableGraphic).GetMethod(
                    "OnPopulateMesh",
                    System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance,
                    null,
                    new[] { typeof(VertexHelper) },
                    null);
                using var vh = new VertexHelper();
                populate!.Invoke(graphic, new object[] { vh });

                // Own standing tiles start at y=506 in 1080x600 top-left -> rect y in 1080x600 centered is 300 - 506 = -206.
                // Top(back): y=506 -> rectY = -206; Mid: y=508.4 -> rectY = -208.4; Face(player side): y=512 -> rectY = -212.
                bool foundBackYellowQuad = false;
                bool foundFrontWhiteQuad = false;
                var v0 = new UIVertex();
                var v2 = new UIVertex();
                for (int i = 0; i + 3 < vh.currentVertCount; i += 4)
                {
                    vh.PopulateUIVertex(ref v0, i);
                    vh.PopulateUIVertex(ref v2, i + 2);
                    if (v0.uv0.y < 0.95f) continue;

                    // Look for quads spanning the own-hand top cap (rectY between -205.5 and -212.5, wide span > 500)
                    float width = Mathf.Abs(v2.position.x - v0.position.x);
                    if (width < 500f) continue;

                    if (v0.position.y <= -205.5f && v0.position.y >= -207.0f &&
                        v2.position.y <= -207.5f && v2.position.y >= -209.5f)
                    {
                        // Back strip: yellow (Back = 0xE49A32 -> R > G > B)
                        Assert.Greater(v0.color.r, v0.color.g);
                        Assert.Greater(v0.color.g, v0.color.b);
                        foundBackYellowQuad = true;
                    }
                    else if (v0.position.y <= -207.5f && v0.position.y >= -209.5f &&
                             v2.position.y <= -211.0f && v2.position.y >= -213.0f)
                    {
                        // Player-facing strip: white (Paper / Edge+white -> high R,G,B)
                        Assert.Greater(v0.color.r, 0.9f);
                        Assert.Greater(v0.color.g, 0.9f);
                        Assert.Greater(v0.color.b, 0.9f);
                        Assert.Greater(v2.color.r, 0.9f);
                        Assert.Greater(v2.color.g, 0.9f);
                        Assert.Greater(v2.color.b, 0.9f);
                        foundFrontWhiteQuad = true;
                    }
                }

                Assert.IsTrue(foundBackYellowQuad, "Own standing tile top back strip must be yellow.");
                Assert.IsTrue(foundFrontWhiteQuad, "Own standing tile top player-facing strip must be white.");
            }
            finally
            {
                UnityEngine.Object.DestroyImmediate(root);
                UnityEngine.Object.DestroyImmediate(dummy);
            }
        }

        [Test]
        public void V3TableGraphic_PerspectiveAndCompassAlignment_HoldAtDefaultDepths()
        {
            var graphicObj = new GameObject("V3MeshBounds", typeof(RectTransform));
            var dummy = new Texture2D(1, 1);
            try
            {
                var graphic = graphicObj.AddComponent<V3TableGraphic>();
                graphic.rectTransform.sizeDelta = new Vector2(1080f, 600f);
                graphic.Perspective = true;
                graphic.RenderOwnHand = true;
                graphic.InitTextureForTest(dummy);
                Assert.IsFalse(graphic.raycastTarget, "V3TableGraphic must not intercept pointer raycasts by default.");
                Assert.AreEqual(200, graphic.Model.Skin.riverDepth);
                Assert.AreEqual(230, graphic.Model.Skin.meldDepth);

                graphic.Model.HasBoardData = true;
                graphic.Model.CurrentTurnSeat = 2;
                graphic.Model.DealerSeat = 1;
                for (int s = 0; s < 4; s++)
                {
                    graphic.Model.Public[s].Count = 13;
                    graphic.Model.Public[s].Wind = (s + 3) % 4;
                    graphic.Model.Public[s].Score = 25000 - s * 1000;
                    graphic.Model.Public[s].HasScore = true;
                    graphic.Model.Public[s].Riichi = s == 1;
                    graphic.Model.Public[s].Marker = s == 1 ? 3 : 0;
                    for (int r = 0; r < 18; r++) graphic.Model.Public[s].River.Add(r % 37);
                    graphic.Model.Public[s].Groups.Add(new V3Group(new[] { 10, 10, 10 }, 1));
                }
                graphic.Model.Hand.AddRange(new[] { 0, 1, 2, 3, 4, 5, 6, 7, 8, 9 });
                graphic.Model.Drawn = 34;

                var populate = typeof(V3TableGraphic).GetMethod(
                    "OnPopulateMesh",
                    System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance,
                    null,
                    new[] { typeof(VertexHelper) },
                    null);
                using var vh = new VertexHelper();
                populate!.Invoke(graphic, new object[] { vh });

                Assert.That(vh.currentVertCount, Is.InRange(100, 64000));
                var v = new UIVertex();
                for (int i = 0; i < vh.currentVertCount; i++)
                {
                    vh.PopulateUIVertex(ref v, i);
                    Assert.IsTrue(graphic.rectTransform.rect.Contains(v.position), $"Vertex {i} clipped: {v.position}");
                }

                // Verify compass edge and side river alignment under perspective
                foreach (int s in new[] { 1, 3 })
                {
                    int sign = s == 1 ? -1 : 1;
                    var p = V3TableGraphic.Project(s, 0, 77, 0, true, true);
                    var rim = V3TableGraphic.CompassPoint(sign * 109, p.y - 267, true);
                    Assert.That(sign * (p.x - rim.x), Is.InRange(10.4f, 11.6f));
                }
            }
            finally
            {
                UnityEngine.Object.DestroyImmediate(graphicObj);
                UnityEngine.Object.DestroyImmediate(dummy);
            }
        }

        [Test]
        public void PlayerTableV3Mapper_FormatRoundName_MapsZeroBasedRoundNumbersAcrossEastAndSouth()
        {
            var expected = new Dictionary<(uint Wind, uint Round), string>
            {
                { (0u, 0u), "东一局" },
                { (0u, 1u), "东二局" },
                { (0u, 2u), "东三局" },
                { (0u, 3u), "东四局" },
                { (1u, 0u), "南一局" },
                { (1u, 1u), "南二局" },
                { (1u, 2u), "南三局" },
                { (1u, 3u), "南四局" }
            };

            foreach (var entry in expected)
            {
                Assert.AreEqual(entry.Value, PlayerTableV3Mapper.FormatRoundName(entry.Key.Wind, entry.Key.Round),
                    $"Mismatch for wind={entry.Key.Wind} round={entry.Key.Round}");
            }
        }

        [Test]
        public void PlayerTableV3Mapper_RealAdjacentRounds_TracksAdvanceRenchanAndWindSwitch()
        {
            var progression = new MatchProgression(new MatchRuleConfig(length: MatchLength.Hanchan, allowWestExtension: false));
            long[] scores = { 25000L, 25000L, 25000L, 25000L };
            var rootGo = new GameObject("V3RealRoundProjectionTest", typeof(RectTransform));
            try
            {
                var viewComp = rootGo.AddComponent<V3TableView>();
                V3TableResources resources = V3TableThemeLoader.Load();
                viewComp.Initialize(resources, null, renderOwnHand: false);
                var mapper = new PlayerTableProjectionMapper(new SystemTableClientClock());

                void ProjectAndApply(int wind, int number, int dealer, int honba, string expectedRoundText, string roundId)
                {
                    var spec = new RoundSpec(roundId, dealer, wind, number, honba, scores, 0);
                    RoundStateMachine round = RoundStateMachine.CreateDealt(
                        spec,
                        TilePositionMap.CreateDealt(RecordedRandomDraw.Standard(roundId + "-wall"), dealer));
                    var identity = new TableProjectionIdentity(
                        new ContractsSessionId("sess_adj"),
                        new ContractsRoundId(roundId),
                        new ContractsStateVersion(1),
                        new ContractsEventSeq(0),
                        new ContractsStreamCursor(new ContractsStreamVersion(1), new ContractsProjectionSeq(1)),
                        new ContractsSessionVersion(1));
                    var publicFacts = new[]
                    {
                        new TableSeatPublicFacts(0, false, null, null),
                        new TableSeatPublicFacts(1, false, null, null),
                        new TableSeatPublicFacts(2, false, null, null),
                        new TableSeatPublicFacts(3, false, null, null)
                    };
                    var privateFacts = new[]
                    {
                        new TableSeatPrivateFacts(0, false, false, null),
                        new TableSeatPrivateFacts(1, false, false, null),
                        new TableSeatPrivateFacts(2, false, false, null),
                        new TableSeatPrivateFacts(3, false, false, null)
                    };
                    var ctx = new TableProjectionContext(identity, new TableProjectionPolicy(), null, publicFacts, privateFacts);
                    var cheatEconomy = new CheatEconomyConfig(true, 120, new Dictionary<string, int>());
                    PlayerSnapshotView contractSnap = TableVisibilityProjection.ProjectPlayerSnapshot(
                        round,
                        CheatState.Initialize(cheatEconomy),
                        0,
                        ctx);
                    PlayerSnapshot wireSnap = ProjectionWireMapper.MapPlayerSnapshot(contractSnap);
                    var binding = new TableSessionBinding(
                        new ContractsSessionId("sess_adj"),
                        new Mahjong.Contracts.RoomId("room_adj"),
                        "table_adj",
                        Mahjong.Contracts.ProtocolRole.Player,
                        0,
                        new ConnectionEpoch(1),
                        new OwnerEpoch(1),
                        new BindingEpoch(1),
                        new Mahjong.Contracts.RequestScope(
                            new Mahjong.Contracts.RequestScopeId("room_adj:seat:0"),
                            "acc_0",
                            Mahjong.Contracts.ProtocolRole.Player,
                            new Mahjong.Contracts.RoomId("room_adj"),
                            1000L,
                            2000L),
                        new Mahjong.Contracts.StreamBaseline(
                            new ContractsStateVersion(1),
                            new ContractsEventSeq(0),
                            new ContractsStreamCursor(new ContractsStreamVersion(1), new ContractsProjectionSeq(1))));
                    var sessionState = new SessionViewState(
                        1L,
                        TableConnectionState.Ready,
                        binding,
                        wireSnap,
                        null,
                        null,
                        null,
                        null,
                        true);
                    PlayerTableViewState tableView = mapper.Project(sessionState);
                    V3TableRenderState renderState = PlayerTableV3Mapper.Map(tableView, resources.DefaultAppearance);
                    viewComp.ApplyState(renderState);

                    Assert.AreEqual(expectedRoundText, renderState.RoundName);
                    Assert.AreEqual(expectedRoundText, viewComp.RoundLabel!.text);
                    Assert.IsTrue(viewComp.HonbaLabel!.text == $"x{honba}" || viewComp.HonbaLabel.text == $"×{honba}");
                    Assert.AreEqual((0 - dealer + 4) % 4, renderState.DealerSeat);
                }

                // 1. First wind in MatchProgression (roundWind=1, roundNumber=0 -> "南一局")
                ProjectAndApply(1, 0, 0, 0, "南一局", "adj-r1");

                // 2. Non-dealer win -> advances to roundNumber=1 ("南二局"), dealer shifts to 1
                var nextAdvance = (ProgressionResult.NextRound)progression.NextRound(
                    new ProgressionInput(0, 1, 0, 0, scores, RoundOutcome.Ron(1, 0), 0, false));
                Assert.AreEqual((1, 1, 1, 0), (nextAdvance.RoundWind, nextAdvance.RoundNumber, nextAdvance.DealerSeat, nextAdvance.HonbaSticks));
                ProjectAndApply(nextAdvance.RoundWind, nextAdvance.RoundNumber, nextAdvance.DealerSeat, nextAdvance.HonbaSticks, "南二局", "adj-r2");

                // 3. Dealer renchan (tenpai draw) -> stays at roundNumber=1 ("南二局"), honba increments to 1
                var nextRenchan = (ProgressionResult.NextRound)progression.NextRound(
                    new ProgressionInput(nextAdvance.DealerSeat, nextAdvance.RoundWind, nextAdvance.RoundNumber, nextAdvance.HonbaSticks,
                        scores, RoundOutcome.ExhaustiveDraw(new[] { 0, 1 }), 0, false));
                Assert.AreEqual((1, 1, 1, 1), (nextRenchan.RoundWind, nextRenchan.RoundNumber, nextRenchan.DealerSeat, nextRenchan.HonbaSticks));
                ProjectAndApply(nextRenchan.RoundWind, nextRenchan.RoundNumber, nextRenchan.DealerSeat, nextRenchan.HonbaSticks, "南二局", "adj-r3");

                // 4. Wind switch: wind=1 roundNumber=3 ("南四局") -> wind=2 roundNumber=0 ("西一局")
                ProjectAndApply(1, 3, 3, 0, "南四局", "adj-r4");
                var nextWind = (ProgressionResult.NextRound)progression.NextRound(
                    new ProgressionInput(3, 1, 3, 0, scores, RoundOutcome.Tsumo(1), 0, false));
                Assert.AreEqual((2, 0, 0, 0), (nextWind.RoundWind, nextWind.RoundNumber, nextWind.DealerSeat, nextWind.HonbaSticks));
                ProjectAndApply(nextWind.RoundWind, nextWind.RoundNumber, nextWind.DealerSeat, nextWind.HonbaSticks, "西一局", "adj-r5");
            }
            finally
            {
                UnityEngine.Object.DestroyImmediate(rootGo);
            }
        }

        [Test]
        public void PlayerTableV3Mapper_AddedKanMapsDistinctFourthFaceAndGraphicRendersAllFourFaces()
        {
            void VerifyAddedKanCase(uint[] tileIds, uint calledTileId, int[] expectedFourFaces)
            {
                PlayerTableViewState view = BuildViewState(
                    ownSeat: 0, dealerSeat: 0, currentSeat: 0,
                    roundWind: 0, roundNumber: 0, honba: 0, riichiSticks: 0, wallRemaining: 50,
                    scores: new[] { 25000L, 25000L, 25000L, 25000L },
                    riichiFlags: new[] { false, false, false, false });

                var seats = new List<PlayerSeatState>(view.Seats);
                seats[0] = new PlayerSeatState(
                    0, true, 10u, false,
                    Array.Empty<PlayerDiscardState>(),
                    new[]
                    {
                        new PlayerMeldState(PlayerMeldKind.AddedKan, tileIds, calledTileId, fromSeat: 3, isPlaceholder: false),
                        new PlayerMeldState(PlayerMeldKind.ClosedKan, Array.Empty<uint>(), null, fromSeat: -1, isPlaceholder: true, placeholderOrdinal: 0)
                    },
                    meldsAreOwnerOnly: false);

                var customView = new PlayerTableViewState(
                    view.Identity, view.ConnectionState, view.Board, seats, view.Own,
                    view.Clocks, view.Paused, view.Gaps);

                V3TableRenderState v3 = PlayerTableV3Mapper.Map(customView);
                Assert.AreEqual(2, v3.Public[0].Groups.Count);
                V3Group addedGroup = v3.Public[0].Groups[0];
                Assert.IsTrue(addedGroup.Added);
                Assert.AreEqual(0, addedGroup.Called, "Caller fromSeat=3 relative to seat 0 must map to source=0 (Left).");
                CollectionAssert.AreEqual(new[] { expectedFourFaces[0], expectedFourFaces[1], expectedFourFaces[2] }, addedGroup.Values);
                Assert.AreEqual(expectedFourFaces[3], addedGroup.AddedValue);

                V3Group closedPlaceholder = v3.Public[0].Groups[1];
                CollectionAssert.AreEqual(new[] { -1, -1, -1, -1 }, closedPlaceholder.Values);

                var go = new GameObject("V3AddedKanMeshTest", typeof(RectTransform), typeof(CanvasRenderer));
                var dummy = new Texture2D(1, 1);
                try
                {
                    var graphic = go.AddComponent<V3TableGraphic>();
                    graphic.rectTransform.sizeDelta = new Vector2(1080f, 600f);
                    graphic.RenderOwnHand = false;
                    graphic.Perspective = true;
                    graphic.InitTextureForTest(dummy);
                    Assert.AreEqual(230, graphic.Model.Skin.meldDepth);

                    // Populate mesh with only the two melds (isolate meld quads cleanly from other groups)
                    graphic.Model = new V3TableRenderState { HasBoardData = false };
                    graphic.Model.Public[0].Groups.Add(addedGroup);
                    graphic.Model.Public[0].Groups.Add(closedPlaceholder);

                    var populate = typeof(V3TableGraphic).GetMethod(
                        "OnPopulateMesh",
                        System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance,
                        null, new[] { typeof(VertexHelper) }, null)!;
                    using var vh = new VertexHelper();
                    populate.Invoke(graphic, new object[] { vh });

                    // In Pile(), stacked AddedKan emits [called, added, pon1, pon2]; verify face indices and vertical stacking.
                    var expectedRenderOrder = new[] { expectedFourFaces[0], expectedFourFaces[3], expectedFourFaces[1], expectedFourFaces[2] };
                    var matchedFaces = new List<(int Face, float Y)>();
                    var v = new UIVertex();
                    for (int i = 0; i + 3 < vh.currentVertCount; i += 4)
                    {
                        vh.PopulateUIVertex(ref v, i + 1); // quad vertex b holds uv.max
                        for (int f = 0; f < V3FaceCatalog.TileTypeCount; f++)
                        {
                            Rect expectedUv = V3FaceSheet.UV(f, 0);
                            if (Mathf.Abs(v.uv0.x - expectedUv.xMax) < 0.0002f &&
                                Mathf.Abs(v.uv0.y - expectedUv.yMax) < 0.0002f)
                            {
                                matchedFaces.Add((f, v.position.y));
                                break;
                            }
                        }
                    }

                    Assert.AreEqual(4, matchedFaces.Count, "Expected exactly 4 face quads (ClosedKan placeholder must leak 0 faces).");
                    for (int i = 0; i < 4; i++)
                    {
                        Assert.AreEqual(expectedRenderOrder[i], matchedFaces[i].Face,
                            $"Mismatch at rendered quad {i} for AddedKan [{string.Join(",", expectedRenderOrder)}]");
                    }
                    Assert.Greater(matchedFaces[1].Y, matchedFaces[0].Y,
                        "AddedKan 4th tile must stack visually above the called tile (larger screen Y in Unity UI).");
                }
                finally
                {
                    UnityEngine.Object.DestroyImmediate(go);
                    UnityEngine.Object.DestroyImmediate(dummy);
                }
            }

            // [16,17,18,19] called 16: normal man5 [4,4,4] + added red man5r [34]
            VerifyAddedKanCase(new uint[] { 16, 17, 18, 19 }, 16u, new[] { 4, 4, 4, 34 });
            // Reverse [19,16,17,18] called 19: called red man5r [34] + man5 [4,4] + added normal man5 [4]
            VerifyAddedKanCase(new uint[] { 19, 16, 17, 18 }, 19u, new[] { 34, 4, 4, 4 });
        }

        [Test]
        public void PlayerTableV3Mapper_RotatesSeatsWindsDealerTurnAndNeverDoubleDeductsRiichi()
        {
            for (int ownSeat = 0; ownSeat < 4; ownSeat++)
            {
                for (int dealerSeat = 0; dealerSeat < 4; dealerSeat++)
                {
                    int currentSeat = (dealerSeat + 1) % 4;
                    PlayerTableViewState view = BuildViewState(
                        ownSeat: ownSeat,
                        dealerSeat: dealerSeat,
                        currentSeat: currentSeat,
                        roundWind: 1,
                        roundNumber: 1,
                        honba: 3,
                        riichiSticks: 2,
                        wallRemaining: 42,
                        scores: new[] { 24000L, 26000L, 25000L, 23000L },
                        riichiFlags: new[] { true, false, false, true });

                    V3TableRenderState v3 = PlayerTableV3Mapper.Map(view);

                    Assert.IsTrue(v3.HasBoardData);
                    Assert.AreEqual("南二局", v3.RoundName);
                    Assert.AreEqual(42, v3.Remaining);
                    Assert.AreEqual(2, v3.RiichiSticks);
                    Assert.AreEqual(3, v3.Honba);

                    for (int screenSeat = 0; screenSeat < 4; screenSeat++)
                    {
                        int expectedAbs = (ownSeat + 4 - screenSeat) % 4;
                        int expectedWind = (expectedAbs - dealerSeat + 4) % 4;
                        long expectedScore = new[] { 24000L, 26000L, 25000L, 23000L }[expectedAbs];

                        Assert.AreEqual(expectedWind, v3.Wind(screenSeat), $"own={ownSeat} dealer={dealerSeat} screen={screenSeat}");
                        Assert.IsTrue(v3.Public[screenSeat].HasScore);
                        // Riichi player score must stay 24000/23000 (not 23000/22000).
                        Assert.AreEqual(expectedScore, v3.Score(screenSeat));
                        Assert.AreEqual(expectedAbs == dealerSeat, v3.Public[screenSeat].IsDealer);
                        Assert.AreEqual(expectedAbs == currentSeat, v3.Public[screenSeat].IsCurrentTurn);
                        Assert.AreEqual(expectedAbs == 0 || expectedAbs == 3, v3.Public[screenSeat].Riichi);
                    }

                    Assert.AreEqual((ownSeat - dealerSeat + 4) % 4, v3.DealerSeat);
                    Assert.AreEqual((ownSeat - currentSeat + 4) % 4, v3.CurrentTurnSeat);
                }
            }
        }

        [Test]
        public void PlayerTableV3Mapper_MissingBoardDataProducesNoFakeValues()
        {
            var identity = new PlayerTableIdentity(
                1, "sess_1", "room_1", string.Empty, PlayerTableRole.Player, 0,
                1, 1, 1, 0, 0, 0, 0, false, "scope_1");
            var emptyBoard = new PlayerBoardState(
                hasData: false,
                phase: PlayerGamePhase.Unknown,
                roundWind: 0,
                roundNumber: 0,
                honba: 0,
                riichiSticks: 0,
                dealerSeat: -1,
                currentSeat: -1,
                wallRemaining: 0,
                doraIndicators: Array.Empty<uint>(),
                scores: Array.Empty<PlayerTableScore>(),
                lastDiscard: null,
                paused: false,
                sessionFinished: false,
                finishReason: string.Empty,
                finalScores: Array.Empty<PlayerTableScore>(),
                rankings: Array.Empty<int>(),
                settlementRoundId: string.Empty);

            var emptyView = new PlayerTableViewState(
                identity,
                TableConnectionState.Connecting,
                emptyBoard,
                Array.Empty<PlayerSeatState>(),
                null,
                Array.Empty<PlayerClockState>(),
                false,
                Array.Empty<string>());

            V3TableRenderState v3 = PlayerTableV3Mapper.Map(emptyView);
            Assert.IsFalse(v3.HasBoardData);
            Assert.AreEqual("-", v3.RoundName);
            Assert.AreEqual(0, v3.Remaining);
            Assert.AreEqual(0, v3.RiichiSticks);
            Assert.AreEqual(0, v3.Honba);
            Assert.AreEqual(-1, v3.DealerSeat);
            Assert.AreEqual(-1, v3.CurrentTurnSeat);
            for (int s = 0; s < 4; s++)
            {
                Assert.AreEqual(-1, v3.Wind(s));
                Assert.IsFalse(v3.Public[s].HasScore);
                Assert.AreEqual(0, v3.Public[s].River.Count);
            }
        }

        private static PlayerTableViewState BuildViewState(
            int ownSeat,
            int dealerSeat,
            int currentSeat,
            uint roundWind,
            uint roundNumber,
            uint honba,
            uint riichiSticks,
            uint wallRemaining,
            long[] scores,
            bool[] riichiFlags)
        {
            var scoreList = new List<PlayerTableScore>(4);
            var seatList = new List<PlayerSeatState>(4);
            for (int s = 0; s < 4; s++)
            {
                scoreList.Add(new PlayerTableScore(s, scores[s]));
                var discards = new List<PlayerDiscardState>();
                if (riichiFlags[s])
                {
                    discards.Add(new PlayerDiscardState(19u, 1u, riichiDiscard: true, tsumogiri: false));
                }
                seatList.Add(new PlayerSeatState(
                    s,
                    hasPublicData: true,
                    handCount: s == currentSeat ? 14u : 13u,
                    riichi: riichiFlags[s],
                    discards: discards,
                    melds: Array.Empty<PlayerMeldState>(),
                    meldsAreOwnerOnly: false));
            }

            var board = new PlayerBoardState(
                hasData: true,
                phase: PlayerGamePhase.Discard,
                roundWind: roundWind,
                roundNumber: roundNumber,
                honba: honba,
                riichiSticks: riichiSticks,
                dealerSeat: dealerSeat,
                currentSeat: currentSeat,
                wallRemaining: wallRemaining,
                doraIndicators: new uint[] { 0u },
                scores: scoreList,
                lastDiscard: null,
                paused: false,
                sessionFinished: false,
                finishReason: string.Empty,
                finalScores: Array.Empty<PlayerTableScore>(),
                rankings: Array.Empty<int>(),
                settlementRoundId: string.Empty);

            var own = new PlayerOwnState(
                ownSeat,
                "round_1",
                new uint[] { 0, 4, 8, 12, 16, 19, 36, 40, 44, 72, 76, 80, 108 },
                null,
                Array.Empty<uint>(),
                Array.Empty<uint>(),
                false,
                null,
                Array.Empty<PlayerLegalActionState>(),
                null,
                new PlayerControlState(1, false, 1));

            var identity = new PlayerTableIdentity(
                1, "sess_1", "room_1", "round_1", PlayerTableRole.Player, ownSeat,
                1, 1, 1, 10, 20, 1, 10, true, $"room_1:seat:{ownSeat}");

            return new PlayerTableViewState(
                identity,
                TableConnectionState.Ready,
                board,
                seatList,
                own,
                Array.Empty<PlayerClockState>(),
                false,
                Array.Empty<string>());
        }
    }
}
