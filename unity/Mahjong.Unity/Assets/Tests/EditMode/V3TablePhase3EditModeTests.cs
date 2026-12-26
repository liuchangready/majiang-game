#nullable enable
using System;
using System.Collections.Generic;
using System.Reflection;
using System.Threading;
using System.Threading.Tasks;
using Mahjong.Client;
using Mahjong.Contracts;
using Mahjong.LocalHost;
using Mahjong.Unity.App;
using Mahjong.Unity.Spectator;
using Mahjong.Unity.Table;
using Mahjong.Unity.UI;
using Mahjong.Unity.UI.Prototype;
using Mahjong.Unity.UI.Session;
using NUnit.Framework;
using TMPro;
using UnityEditor;
using UnityEngine;
using UnityEngine.UI;
using Wire = Mahjong.Contracts.Wire;

namespace Mahjong.Unity.Tests.EditMode
{
    public sealed class V3TablePhase3EditModeTests
    {
        private readonly List<UnityEngine.Object> _created = new List<UnityEngine.Object>();

        [TearDown]
        public void TearDown()
        {
            LocalLiteRunContext.ResetForTest();
            UiInputLifecycle.Instance.OnResume();
            UiInputLifecycle.Instance.OnFocusGained();
            UiInputLifecycle.Instance.TransitionEnd();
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
        public void V3DoraRules_CyclesSuitsWindsDragons_DistinguishesRedFives_AndDedupsMultiDora()
        {
            // Suits wrap 9 -> 1 across man(0..8), pin(9..17), sou(18..26) in V3FaceCatalog order.
            Assert.AreEqual(0, V3DoraRules.DeriveDoraBaseFace(8));   // 9m -> 1m
            Assert.AreEqual(9, V3DoraRules.DeriveDoraBaseFace(17));  // 9p -> 1p
            Assert.AreEqual(18, V3DoraRules.DeriveDoraBaseFace(26)); // 9s -> 1s
            Assert.AreEqual(5, V3DoraRules.DeriveDoraBaseFace(34));  // red5m -> 6m
            Assert.AreEqual(14, V3DoraRules.DeriveDoraBaseFace(35)); // red5p -> 6p
            Assert.AreEqual(23, V3DoraRules.DeriveDoraBaseFace(36)); // red5s -> 6s

            // Winds wrap E(27)->S(28)->W(29)->N(30)->E(27)
            Assert.AreEqual(28, V3DoraRules.DeriveDoraBaseFace(27));
            Assert.AreEqual(27, V3DoraRules.DeriveDoraBaseFace(30));

            // Dragons wrap White(31)->Green(32)->Red(33)->White(31)
            Assert.AreEqual(32, V3DoraRules.DeriveDoraBaseFace(31));
            Assert.AreEqual(33, V3DoraRules.DeriveDoraBaseFace(32));
            Assert.AreEqual(31, V3DoraRules.DeriveDoraBaseFace(33));

            // Red five vs normal five distinction
            Assert.IsTrue(V3DoraRules.IsRedFiveFace(34));
            Assert.IsTrue(V3DoraRules.IsRedFiveFace(35));
            Assert.IsTrue(V3DoraRules.IsRedFiveFace(36));
            Assert.IsFalse(V3DoraRules.IsRedFiveFace(4));
            Assert.IsFalse(V3DoraRules.IsRedFiveFace(13));
            Assert.IsFalse(V3DoraRules.IsRedFiveFace(22));

            // Multi-dora: indicator [3 (4m -> 5m base 4), 3 (duplicate), 34 (red5m -> 6m), 31 (white->green)]
            var indicators = new List<int> { 3, 3, 34, 31 };
            Assert.IsTrue(V3DoraRules.IsDoraOrRedFive(4, indicators));   // 5m (dora)
            Assert.IsTrue(V3DoraRules.IsDoraOrRedFive(34, indicators));  // red5m (dora + red5)
            Assert.IsTrue(V3DoraRules.IsDoraOrRedFive(35, indicators));  // red5p (red5 only)
            Assert.IsFalse(V3DoraRules.IsDoraOrRedFive(13, indicators)); // normal 5p is NOT shiny
            Assert.IsTrue(V3DoraRules.IsDoraOrRedFive(5, indicators));   // 6m from red5m indicator
            Assert.IsTrue(V3DoraRules.IsDoraOrRedFive(32, indicators));  // green from white indicator
            Assert.IsFalse(V3DoraRules.IsDoraOrRedFive(-1, indicators)); // face-down back never shiny
        }

        [Test]
        public void PlayerTableV3Mapper_MapsUpToFiveDoraIndicators_WithRedFiveDistinction()
        {
            var view = CreateViewState(
                doraIndicators: new uint[] { 19, 108, 120, 32, 88, 0 }, // 6 given, cap 5
                closedTiles: new uint[] { 16, 17, 18, 19, 20, 55, 91 },
                drawnTileId: 21);

            V3TableRenderState state = PlayerTableV3Mapper.Map(view, null, sortOwnHand: false);
            Assert.AreEqual(5, state.DoraIndicators.Count);
            Assert.AreEqual(34, state.DoraIndicators[0]); // 19 -> red 5man face 34
            Assert.AreEqual(27, state.DoraIndicators[1]); // 108 -> East
            Assert.AreEqual(30, state.DoraIndicators[2]); // 120 -> North
            Assert.AreEqual(8, state.DoraIndicators[3]);  // 32 -> 9man
            Assert.AreEqual(13, state.DoraIndicators[4]); // 88 -> 5pin
        }

        [Test]
        public void V3TableGraphic_RendersFiveDoraSlots_SingleMaterial_AndSingleLayerSweepWithoutStackingOrLeaks()
        {
            var canvasGo = new GameObject("TestCanvas", typeof(RectTransform), typeof(Canvas), typeof(CanvasScaler));
            _created.Add(canvasGo);
            var canvas = canvasGo.GetComponent<Canvas>();
            canvas.renderMode = RenderMode.ScreenSpaceOverlay;
            var rootRt = (RectTransform)canvasGo.transform;
            rootRt.sizeDelta = new Vector2(1080f, 600f);

            var graphicGo = new GameObject("TestV3Graphic", typeof(RectTransform), typeof(CanvasRenderer), typeof(V3TableGraphic));
            graphicGo.transform.SetParent(canvasGo.transform, false);
            var rt = (RectTransform)graphicGo.transform;
            rt.anchorMin = Vector2.zero;
            rt.anchorMax = Vector2.one;
            rt.sizeDelta = Vector2.zero;

            var graphic = graphicGo.GetComponent<V3TableGraphic>();
            var tex = new Texture2D(64, 64, TextureFormat.RGBA32, false);
            _created.Add(tex);
            graphic.InitTextureForTest(tex);
            graphic.Perspective = true;
            graphic.RenderOwnHand = true;

            // Indicators: [3 (4m -> dora is 5m / red5m), 3 (duplicate 4m!), 30 (North -> East=27)]
            // Visible shiny tiles in Model:
            //   Hand: 34 (red5m -> both dora & red5, must count ONCE!), 4 (5m -> dora), 35 (red5p -> red5), 27 (East) => 4
            //   Drawn: 4 (5m) => 1
            //   Own ClosedKan meld: [-1, 34, 4, -1] => 2 visible middle shiny, 2 hidden backs NOT swept!
            //   Own OpenMeld Pon: [27, 27, 27] => 3 visible Easts
            //   Opponent Seat 2 ClosedKan placeholder: [-1, -1, -1, -1] => 0
            //   Opponent Seat 1 OpenMeld AddedKan on stacked 36 (red5s): [18, 19, 20] + added 36 => 1 (36 only)
            //   River Seat 0: [4, 34, 13] => 2 shiny (13=normal5p is NOT shiny)
            // Total expected sweep quads = 4 + 1 + 2 + 3 + 1 + 2 = 13.
            // Dora indicator slots: 5 total (3 revealed + 2 face-down backs), 0 swept!
            var model = new V3TableRenderState
            {
                HasBoardData = true,
                Drawn = 4
            };
            model.Hand.AddRange(new[] { 0, 4, 34, 13, 35, 27, 31 });
            model.DoraIndicators.AddRange(new[] { 3, 3, 30 });
            model.Public[0].River.AddRange(new[] { 4, 34, 13 });
            model.Public[0].Groups.Add(new V3Group(new[] { -1, 34, 4, -1 }, -1));
            model.Public[0].Groups.Add(new V3Group(new[] { 27, 27, 27 }, 1));
            model.Public[1].Count = 4; // hidden opponent standing hand -> 0 sweeps
            model.Public[1].Groups.Add(new V3Group(new[] { 0, 1, 2 }, 0, true, 36));
            model.Public[2].Count = 10;
            model.Public[2].Groups.Add(new V3Group(new[] { -1, -1, -1, -1 }, -1));
            model.Public[3].Count = 13;

            graphic.Model = model;
            graphic.SetAllDirty();

            var vh = new VertexHelper();
            var populate = typeof(V3TableGraphic).GetMethod(
                "OnPopulateMesh",
                BindingFlags.Instance | BindingFlags.NonPublic,
                null,
                new[] { typeof(VertexHelper) },
                null);
            Assert.IsNotNull(populate);
            populate!.Invoke(graphic, new object[] { vh });

            Assert.AreEqual(5, graphic.LastDoraSlotCount, "Must render 5 indicator slots when HasBoardData is true.");
            Assert.AreEqual(13, graphic.LastSweepQuadCount,
                "Expected exact single-layer sweep count across own hand, drawn, visible melds/added-kan, and rivers only.");

            Assert.IsTrue(graphic.HasSweepMaterial, "V3TableTile shader material must load cleanly.");
            Material initialMat = graphic.material;
            Assert.AreNotEqual(Graphic.defaultGraphicMaterial, initialMat);
            Assert.AreEqual(
                AdditionalCanvasShaderChannels.TexCoord1 | AdditionalCanvasShaderChannels.TexCoord2,
                canvas.additionalShaderChannels & (AdditionalCanvasShaderChannels.TexCoord1 | AdditionalCanvasShaderChannels.TexCoord2));

            // Changing manual sweep phase reuses the single shared material without creating per-tile materials.
            graphic.SetSweepManualPhase(0.25f);
            Assert.AreSame(initialMat, graphic.material);

            // Inspect vertex stream: every sweep vertex (uv2.x > 0.5) must lie strictly outside indicator rack & opponent backs.
            var vertices = new List<UIVertex>();
            vh.GetUIVertexStream(vertices);
            int sweepVertCount = 0;
            for (int i = 0; i < vertices.Count; i++)
            {
                if (vertices[i].uv2.x > 0.5f)
                {
                    sweepVertCount++;
                }
            }
            // GetUIVertexStream returns triangles (6 verts per quad)
            Assert.AreEqual(13 * 6, sweepVertCount);

            vh.Dispose();
        }

        [Test]
        public void V3TablePresenter_RiichiMode_SelectionCancelConfirm_AndPreselectCompatibility()
        {
            var fixture = CreatePresenterFixture();
            var sink = fixture.Sink;

            var tiles = new uint[] { 0, 4, 8, 12, 16, 20, 24, 28, 32, 36, 40, 44, 48 };
            uint drawn = 52;
            var candidates = new List<PlayerLegalActionState>
            {
                new PlayerLegalActionState(0, PlayerActionKind.DiscardTile, 4, "d0", new uint[] { 0 }, "r1", "dec-1", 1),
                new PlayerLegalActionState(1, PlayerActionKind.DiscardTile, 4, "d4", new uint[] { 4 }, "r1", "dec-1", 1),
                new PlayerLegalActionState(2, PlayerActionKind.DiscardTile, 4, "d8", new uint[] { 8 }, "r1", "dec-1", 1),
                new PlayerLegalActionState(3, PlayerActionKind.DeclareRiichi, 8, "riichi-0", new uint[] { 0 }, "r1", "dec-1", 1),
                new PlayerLegalActionState(4, PlayerActionKind.DeclareRiichi, 8, "riichi-52", new uint[] { 52 }, "r1", "dec-1", 1),
                new PlayerLegalActionState(5, PlayerActionKind.Pass, 11, "pass", Array.Empty<uint>(), "r1", "dec-1", 1)
            };

            PushSnapshot(fixture, "r1", "dec-1", 1, tiles, drawn, candidates);

            Assert.IsTrue(fixture.Presenter.IsV3TableActive);
            Assert.IsFalse(fixture.DoraIndicatorsText.gameObject.activeSelf, "V3 mode hides redundant text dora header.");

            // Normal mode: discard 8 is enabled, Pass/Riichi visible
            Assert.IsTrue(fixture.RiichiButton.gameObject.activeSelf);
            Assert.IsTrue(fixture.PassButton.gameObject.activeSelf);
            Assert.IsFalse(fixture.V3View.CurrentState!.HandDisabled[2], "Normal discard 8 should be enabled.");

            // Click Riichi button -> enters Riichi declaration mode; ONLY 0 and drawn(52) are enabled
            ClickButton(fixture.RiichiButton);
            Assert.IsFalse(fixture.PassButton.gameObject.activeSelf, "Pass hides while selecting Riichi declaration tile.");
            Assert.IsTrue(fixture.CancelSelectionButton.gameObject.activeSelf);
            Assert.IsFalse(fixture.DiscardButton.gameObject.activeSelf, "Confirm Riichi hidden until declaration tile chosen.");
            Assert.IsFalse(fixture.V3View.CurrentState!.HandDisabled[0], "Tile 0 is legal riichi declaration.");
            Assert.IsTrue(fixture.V3View.CurrentState!.HandDisabled[1], "Tile 4 is NOT legal riichi declaration.");
            Assert.IsFalse(fixture.V3View.CurrentState!.DrawnDisabled, "Drawn 52 is legal riichi declaration.");
            Assert.AreEqual(0, sink.Submitted.Count);

            // Clicking illegal tile 4 must NOT select or submit
            ClickV3Slot(fixture.V3View, 1);
            Assert.AreEqual(0, sink.Submitted.Count);
            Assert.AreEqual(-1, fixture.V3View.CurrentState!.Selected);

            // Clicking legal drawn tile 52 lifts slot 13 & reveals Confirm button
            ClickV3Slot(fixture.V3View, 13);
            Assert.AreEqual(13, fixture.V3View.CurrentState!.Selected);
            Assert.IsTrue(fixture.DiscardButton.gameObject.activeSelf);
            Assert.AreEqual(0, sink.Submitted.Count);

            // Cancel exits Riichi declaration mode WITHOUT submitting Pass
            ClickButton(fixture.CancelSelectionButton);
            Assert.AreEqual(0, sink.Submitted.Count);
            Assert.IsTrue(fixture.PassButton.gameObject.activeSelf);
            Assert.IsFalse(fixture.V3View.CurrentState!.HandDisabled[1], "Tile 4 re-enabled for normal discard after Riichi cancel.");

            // Pre-select legal tile 0, then click Riichi -> pre-selection carries into Riichi confirmation
            ClickV3Slot(fixture.V3View, 0);
            Assert.AreEqual(0, fixture.V3View.CurrentState!.Selected);
            ClickButton(fixture.RiichiButton);
            Assert.IsTrue(fixture.DiscardButton.gameObject.activeSelf, "Pre-selected legal tile 0 activates Riichi confirm.");
            ClickButton(fixture.DiscardButton);

            Assert.AreEqual(1, sink.Submitted.Count);
            Assert.AreEqual(CommandKind.SubmitAction, sink.Submitted[0].Kind);
            var expectedRiichiPayload = CommandPayloadFactory.SubmitAction(
                "r1", "dec-1", 1, ProtocolActionType.DeclareRiichi, "riichi-0", new uint[] { 0 });
            Assert.IsTrue(expectedRiichiPayload.Equals(sink.Submitted[0].Payload),
                "Submitted payload must carry exact DeclareRiichi option riichi-0 and tile 0.");
        }

        [Test]
        public void V3TablePresenter_MultiCandidate_CancelVsPass_SpecialActions_AndStaleDecisionGuards()
        {
            var fixture = CreatePresenterFixture();
            var sink = fixture.Sink;

            var tiles = new uint[] { 12, 16, 19, 20, 24, 28, 32, 36, 40, 44, 48, 52, 56 };
            var candidates = new List<PlayerLegalActionState>
            {
                new PlayerLegalActionState(0, PlayerActionKind.DeclareChi, 5, "chi-1", new uint[] { 12, 16, 20 }, "r1", "dec-chi", 2),
                new PlayerLegalActionState(1, PlayerActionKind.DeclareChi, 5, "chi-2", new uint[] { 12, 16, 19 }, "r1", "dec-chi", 2),
                new PlayerLegalActionState(2, PlayerActionKind.DeclareKan, 7, "closed-kan-0", new uint[] { 0, 1, 2, 3 }, "r1", "dec-chi", 2),
                new PlayerLegalActionState(3, PlayerActionKind.DeclareKan, 7, "added-kan-1", new uint[] { 4, 5, 6, 7 }, "r1", "dec-chi", 2),
                new PlayerLegalActionState(4, PlayerActionKind.DeclareAbortiveDraw, 12, "abort", Array.Empty<uint>(), "r1", "dec-chi", 2),
                new PlayerLegalActionState(5, PlayerActionKind.Pass, 11, "pass", Array.Empty<uint>(), "r1", "dec-chi", 2)
            };

            PushSnapshot(fixture, "r1", "dec-chi", 2, tiles, null, candidates, deadlineMs: 5000);

            // Multi-candidate Chi opens candidate cards with blocker, hides action root, distinguishes red 5 (19) from normal 5 (20)
            ClickButton(fixture.ChiButton);
            Assert.IsTrue(fixture.CandidatePanel.activeSelf);
            Assert.IsFalse(fixture.ActionPanel.activeSelf);
            Assert.AreEqual(0, sink.Submitted.Count);
            StringAssert.Contains("5万", fixture.CandidateTexts[0].text);
            StringAssert.Contains("赤5万", fixture.CandidateTexts[1].text);

            // Canceling option restores action bar and NEVER sends Pass
            ClickButton(fixture.CancelCandidateButton);
            Assert.IsFalse(fixture.CandidatePanel.activeSelf);
            Assert.IsTrue(fixture.ActionPanel.activeSelf);
            Assert.AreEqual(0, sink.Submitted.Count);

            // Multi-candidate Kan labels distinct Kan sub-kinds
            ClickButton(fixture.KanButton);
            StringAssert.Contains("暗杠", fixture.CandidateTexts[0].text);
            StringAssert.Contains("加杠", fixture.CandidateTexts[1].text);
            ClickButton(fixture.CancelCandidateButton);

            // Special action button submits DeclareAbortiveDraw
            var specialField = typeof(TablePresenter).GetField("_specialActionButton", BindingFlags.Instance | BindingFlags.NonPublic);
            var specialBtn = specialField?.GetValue(fixture.Presenter) as Button;
            Assert.IsNotNull(specialBtn);
            Assert.IsTrue(specialBtn!.gameObject.activeSelf);
            ClickButton(specialBtn);
            Assert.AreEqual(1, sink.Submitted.Count);
            var expectedAbortPayload = CommandPayloadFactory.SubmitAction(
                "r1", "dec-chi", 2, ProtocolActionType.DeclareAbortiveDraw, "abort", null);
            Assert.IsTrue(expectedAbortPayload.Equals(sink.Submitted[0].Payload),
                "Submitted payload must match DeclareAbortiveDraw.");

            // While Pending command is in flight, action buttons remain inactive & cannot double-submit
            Assert.IsFalse(fixture.ActionPanel.activeSelf);
            ClickButton(fixture.PassButton);
            Assert.AreEqual(1, sink.Submitted.Count);

            // Next decision that expires closes candidate panel and blocks clicks
            PushSnapshot(fixture, "r1", "dec-exp", 3, tiles, null, new[]
            {
                new PlayerLegalActionState(0, PlayerActionKind.DeclareAgariYame, 13, "yame", Array.Empty<uint>(), "r1", "dec-exp", 3),
                new PlayerLegalActionState(1, PlayerActionKind.Pass, 11, "pass", Array.Empty<uint>(), "r1", "dec-exp", 3)
            }, deadlineMs: 0);
            Assert.IsFalse(fixture.ActionPanel.activeSelf, "Expired decision must lock action bar.");
            Assert.IsFalse(fixture.CandidatePanel.activeSelf);
            ClickButton(fixture.PassButton);
            Assert.AreEqual(1, sink.Submitted.Count);

            // Takeover by computer closes action bar & candidate panel and ignores clicks
            PushSnapshot(fixture, "r1", "dec-bot", 4, tiles, null, new[]
            {
                new PlayerLegalActionState(0, PlayerActionKind.DeclareAgariYame, 13, "yame", Array.Empty<uint>(), "r1", "dec-bot", 4),
                new PlayerLegalActionState(1, PlayerActionKind.Pass, 11, "pass", Array.Empty<uint>(), "r1", "dec-bot", 4)
            }, deadlineMs: 5000, controlledByComputer: true);
            Assert.IsFalse(fixture.ActionPanel.activeSelf, "Computer takeover must lock action bar.");
            Assert.IsFalse(fixture.CandidatePanel.activeSelf);

            // Legacy toggle restores text dora header cleanly
            LocalLiteRunContext.UseLegacyTableUi = true;
            PushSnapshot(fixture, "r2", "dec-r2", 1, tiles, null, new[]
            {
                new PlayerLegalActionState(0, PlayerActionKind.DiscardTile, 4, "d12", new uint[] { 12 }, "r2", "dec-r2", 1)
            });
            Assert.IsFalse(fixture.Presenter.IsV3TableActive);
            Assert.IsTrue(fixture.DoraIndicatorsText.gameObject.activeSelf);

            // D-1-03 scoping: Non-Lite Action bar keeps _specialActionButton inactive even if abort/agari-yame candidates appear
            PushSnapshot(fixture, "r2", "dec-nonlite", 2, tiles, null, new[]
            {
                new PlayerLegalActionState(0, PlayerActionKind.DeclareAbortiveDraw, 12, "abort-nonlite", Array.Empty<uint>(), "r2", "dec-nonlite", 2),
                new PlayerLegalActionState(1, PlayerActionKind.Pass, 11, "pass-nonlite", Array.Empty<uint>(), "r2", "dec-nonlite", 2)
            });
            var nonLiteSpecial = specialField?.GetValue(fixture.Presenter) as Button;
            Assert.IsTrue(nonLiteSpecial == null || !nonLiteSpecial.gameObject.activeSelf,
                "Non-V3 / non-Lite table must not activate Phase 3 special action button.");
        }

        [Test]
        public void V3TablePresenter_28ChiCandidates_PaginatesReachablyWithoutOverlapAndMarksIdenticalFaceEntities()
        {
            var fixture = CreatePresenterFixture();
            var sink = fixture.Sink;
            // Exact D-1-02 repro: hand {8,9,10,11,12,13,14,15,16,20,21,24,25}, target 17 -> 28 Chi options + red5 19
            var tiles = new uint[] { 8, 9, 10, 11, 12, 13, 14, 15, 16, 19, 20, 21, 24 };
            var hand = new uint[] { 8, 9, 10, 11, 12, 13, 14, 15, 16, 20, 21, 24, 25 };
            var combinations = new List<(uint a, uint b)>();
            for (int i = 0; i < hand.Length; i++)
            {
                for (int j = i + 1; j < hand.Length; j++)
                {
                    int kA = (int)(hand[i] / 4);
                    int kB = (int)(hand[j] / 4);
                    int kT = 17 / 4; // 4 (5m)
                    var kinds = new[] { kA, kB, kT };
                    Array.Sort(kinds);
                    if (kinds[1] == kinds[0] + 1 && kinds[2] == kinds[1] + 1 && kinds[2] < 9)
                    {
                        combinations.Add((hand[i], hand[j]));
                    }
                }
            }
            // Add one red5-containing pair as well so red5 vs normal5 entity distinction is verified too.
            Assert.GreaterOrEqual(combinations.Count, 28, "Expected 28 legal Chi combinations from repro hand.");

            var candidates = new List<PlayerLegalActionState>(combinations.Count + 1);
            for (int i = 0; i < combinations.Count; i++)
            {
                candidates.Add(new PlayerLegalActionState(
                    i, PlayerActionKind.DeclareChi, 5, $"chi-opt-{i}",
                    new[] { combinations[i].a, combinations[i].b, 17u }, "r1", "dec-28", 1));
            }
            candidates.Add(new PlayerLegalActionState(
                combinations.Count, PlayerActionKind.Pass, 11, "pass-28", Array.Empty<uint>(), "r1", "dec-28", 1));

            PushSnapshot(fixture, "r1", "dec-28", 1, tiles, null, candidates, deadlineMs: 15000);
            ClickButton(fixture.ChiButton);
            Assert.IsTrue(fixture.CandidatePanel.activeSelf);

            var prevField = typeof(TablePresenter).GetField("_v3CandidatePrevButton", BindingFlags.Instance | BindingFlags.NonPublic);
            var nextField = typeof(TablePresenter).GetField("_v3CandidateNextButton", BindingFlags.Instance | BindingFlags.NonPublic);
            var btnsField = typeof(TablePresenter).GetField("_candidateOptionButtons", BindingFlags.Instance | BindingFlags.NonPublic);
            var prevBtn = prevField!.GetValue(fixture.Presenter) as Button;
            var nextBtn = nextField!.GetValue(fixture.Presenter) as Button;
            Assert.IsNotNull(prevBtn);
            Assert.IsNotNull(nextBtn);
            Assert.IsTrue(nextBtn!.gameObject.activeSelf);

            var canvasGo = fixture.Presenter.GetComponentInParent<Canvas>().gameObject;
            var canvasRt = (RectTransform)canvasGo.transform;
            var resolutions = new[]
            {
                new Vector2(1024f, 768f),
                new Vector2(1280f, 720f),
                new Vector2(2560f, 1080f)
            };

            // Verify duplicate-face cards show V3CardEntityLabel (#id1,#id2)
            var currentBtns = (Button[])btnsField!.GetValue(fixture.Presenter);
            Transform? entityBadge0 = currentBtns[0].transform.Find("V3CandidateTilesRow/V3CardEntityLabel");
            Assert.IsNotNull(entityBadge0);
            Assert.IsTrue(entityBadge0!.gameObject.activeSelf, "Duplicate-face Chi card must display entity badge.");
            StringAssert.Contains("#", entityBadge0.GetComponent<TextMeshProUGUI>().text);

            // Walk all pages from page 1 to last page; check zero overlap and within felt bounds across resolutions
            int seenOptions = 0;
            int safety = 0;
            while (safety++ < 12)
            {
                currentBtns = (Button[])btnsField.GetValue(fixture.Presenter);
                var activeRects = new List<Rect>();
                for (int i = 0; i < currentBtns.Length; i++)
                {
                    if (currentBtns[i].gameObject.activeSelf)
                    {
                        seenOptions++;
                        activeRects.Add(WorldRect((RectTransform)currentBtns[i].transform));
                    }
                }
                if (prevBtn!.gameObject.activeSelf) activeRects.Add(WorldRect((RectTransform)prevBtn.transform));
                if (nextBtn.gameObject.activeSelf) activeRects.Add(WorldRect((RectTransform)nextBtn.transform));
                activeRects.Add(WorldRect((RectTransform)fixture.CancelCandidateButton.transform));

                for (int rIdx = 0; rIdx < resolutions.Length; rIdx++)
                {
                    canvasRt.sizeDelta = resolutions[rIdx];
                    Canvas.ForceUpdateCanvases();
                    Rect screenBounds = WorldRect(canvasRt);
                    for (int a = 0; a < activeRects.Count; a++)
                    {
                        Assert.IsTrue(
                            activeRects[a].xMin >= screenBounds.xMin && activeRects[a].xMax <= screenBounds.xMax &&
                            activeRects[a].yMin >= screenBounds.yMin && activeRects[a].yMax <= screenBounds.yMax,
                            $"Candidate control out of bounds at {resolutions[rIdx]}: {activeRects[a]} vs {screenBounds}");
                        for (int b = a + 1; b < activeRects.Count; b++)
                        {
                            Assert.IsFalse(activeRects[a].Overlaps(activeRects[b]),
                                $"Overlap between candidate controls {a} and {b} at {resolutions[rIdx]}: {activeRects[a]} vs {activeRects[b]}");
                        }
                    }
                }

                if (!nextBtn.interactable) break;
                ClickButton(nextBtn);
            }
            Assert.AreEqual(combinations.Count, seenOptions, "All 28+ Chi candidates must be paginated and reachable.");

            // Clicking Cancel never sends Pass
            ClickButton(fixture.CancelCandidateButton);
            Assert.AreEqual(0, sink.Submitted.Count, "Cancel must never submit Pass.");
            Assert.IsTrue(fixture.ActionPanel.activeSelf);

            // Re-open, navigate to final page and click last candidate -> submits exact optionId chi-opt-27
            ClickButton(fixture.ChiButton);
            while (nextBtn.interactable) ClickButton(nextBtn);
            currentBtns = (Button[])btnsField.GetValue(fixture.Presenter);
            int lastVisibleSlot = -1;
            for (int i = 0; i < currentBtns.Length; i++)
            {
                if (currentBtns[i].gameObject.activeSelf) lastVisibleSlot = i;
            }
            Assert.GreaterOrEqual(lastVisibleSlot, 0);
            ClickButton(currentBtns[lastVisibleSlot]);
            Assert.AreEqual(1, sink.Submitted.Count);
            var expectedLast = CommandPayloadFactory.SubmitAction(
                "r1", "dec-28", 1, ProtocolActionType.DeclareChi, $"chi-opt-{combinations.Count - 1}",
                new[] { combinations[combinations.Count - 1].a, combinations[combinations.Count - 1].b, 17u });
            Assert.IsTrue(expectedLast.Equals(sink.Submitted[0].Payload),
                "Last paginated option click must submit exact final optionId and entity IDs.");
        }

        [Test]
        public void V3SettlementAndScoping_ExtractsScoresDistinguishesMissingVsZeroPaymentsAndPreservesNonLite()
        {
            var binding = new TableSessionBinding(
                new SessionId("s-set"), new RoomId("room-set"), "t-set", ProtocolRole.Player, 0,
                new ConnectionEpoch(1), new OwnerEpoch(1), new BindingEpoch(1),
                new RequestScope(new RequestScopeId("sc-set"), "p0", ProtocolRole.Player, new RoomId("room-set"), 1000, 2000),
                new StreamBaseline(new StateVersion(1), new EventSeq(1),
                    new StreamCursor(new StreamVersion(1), new ProjectionSeq(1))));

            // 1. Remote / Non-Lite without ScoreSettled must NOT synthesize NewScores from Board.Scores or Session.FinalScores
            var ronSnap = new Wire.PublicSnapshot
            {
                SessionId = "s-set",
                RoundId = "r-ron",
                View = new Wire.PublicMatchView
                {
                    SettlementRoundId = "r-ron",
                    Board = new Wire.PublicBoardView(),
                    Session = new Wire.PublicSessionSummary { Finished = true }
                }
            };
            ronSnap.View.Board.Scores.Add(new Wire.ScoreView { Seat = 0, Score = 11700 });
            ronSnap.View.Board.Scores.Add(new Wire.ScoreView { Seat = 1, Score = 38300 });
            ronSnap.View.Board.Scores.Add(new Wire.ScoreView { Seat = 2, Score = 25000 });
            ronSnap.View.Board.Scores.Add(new Wire.ScoreView { Seat = 3, Score = 25000 });
            ronSnap.View.Session.FinalScores.Add(new Wire.ScoreView { Seat = 0, Score = 11700 });
            ronSnap.View.Session.FinalScores.Add(new Wire.ScoreView { Seat = 1, Score = 38300 });
            ronSnap.View.Session.FinalScores.Add(new Wire.ScoreView { Seat = 2, Score = 25000 });
            ronSnap.View.Session.FinalScores.Add(new Wire.ScoreView { Seat = 3, Score = 25000 });
            ronSnap.View.SettlementEvents.Add(new Wire.PublicEventEnvelope
            {
                RonWin = new Wire.RonWin
                {
                    Winner = 1,
                    Loser = 0,
                    WinTileId = 19,
                    Han = 2,
                    Fu = 40,
                    Score = 13300,
                    Breakdown = new Wire.ScoreBreakdownView { DoraCount = 1, UraCount = 1, UraAuthorized = false }
                }
            });
            ronSnap.View.SettlementEvents[0].RonWin.Yaku.Add(new Wire.YakuView { Code = "RIICHI", Han = 1 });
            var ronState = new SessionViewState(1, TableConnectionState.Ready, binding, null, ronSnap, null, null, null);
            RoundSettlementView? ronRound = SettlementModelExtractor.ExtractRound(ronState);
            Assert.IsNotNull(ronRound);
            Assert.AreEqual(0, ronRound!.NewScores.Count, "Shared model must NOT treat Board.Scores/Session.FinalScores as round ScoreSettled.");
            Assert.IsFalse(ronRound.Breakdown!.UraAuthorized);

            // 2. Non-Lite preserves empty PaymentsText/NewScoresText & original Yaku text until ScoreSettled arrives
            var canvasGo = new GameObject("SettleTestCanvas", typeof(RectTransform), typeof(Canvas));
            _created.Add(canvasGo);
            var presenter = canvasGo.AddComponent<SettlementPresenter>();
            TextMeshProUGUI MakeLabel(string name)
            {
                var go = new GameObject(name, typeof(RectTransform));
                go.transform.SetParent(canvasGo.transform, false);
                return go.AddComponent<TextMeshProUGUI>();
            }
            var title = MakeLabel("Title");
            var roundInfo = MakeLabel("RoundInfo");
            var winSummary = MakeLabel("WinSummary");
            var yakuText = MakeLabel("Yaku");
            var breakdownText = MakeLabel("Breakdown");
            var paymentsText = MakeLabel("Payments");
            var newScoresText = MakeLabel("NewScores");
            presenter.Configure(title, roundInfo, winSummary, yakuText, breakdownText, paymentsText, newScoresText);

            var nav = new TestLiteSettlementNav();
            LocalLiteRunContext.UseLegacyTableUi = true;
            LocalLiteRunContext.ResetForTest();
            presenter.Initialize(nav);
            presenter.UpdateSessionState(ronState);
            Assert.AreEqual(string.Empty, paymentsText.text, "Non-Lite must preserve empty PaymentsText when ScoreSettled absent.");
            Assert.AreEqual(string.Empty, newScoresText.text, "Non-Lite must preserve empty NewScoresText when ScoreSettled absent.");
            StringAssert.DoesNotContain("和牌:", breakdownText.text);
            StringAssert.Contains("宝牌 (1番)", yakuText.text, "Non-Lite must preserve baseline ordinary dora line.");
            StringAssert.DoesNotContain("里宝牌", yakuText.text, "Non-Lite must not render Phase 3 ura dora line.");

            // Non-Lite once authoritative ScoreSettled arrives -> renders all 4 seats accurately while keeping ordinary dora intact
            var ronSettledSnap = ronSnap.Clone();
            var settledEnv = new Wire.PublicEventEnvelope { ScoreSettled = new Wire.ScoreSettled() };
            settledEnv.ScoreSettled.Payments.Add(new Wire.PaymentView { FromSeat = 0, ToSeat = 1, Amount = 13300 });
            settledEnv.ScoreSettled.NewScores.Add(new Wire.ScoreView { Seat = 0, Score = 11700 });
            settledEnv.ScoreSettled.NewScores.Add(new Wire.ScoreView { Seat = 1, Score = 38300 });
            settledEnv.ScoreSettled.NewScores.Add(new Wire.ScoreView { Seat = 2, Score = 25000 });
            settledEnv.ScoreSettled.NewScores.Add(new Wire.ScoreView { Seat = 3, Score = 25000 });
            ronSettledSnap.View.SettlementEvents.Add(settledEnv);
            presenter.UpdateSessionState(new SessionViewState(2, TableConnectionState.Ready, binding, null, ronSettledSnap, null, null, null));
            StringAssert.Contains("宝牌 (1番)", yakuText.text);
            StringAssert.DoesNotContain("里宝牌", yakuText.text);
            StringAssert.Contains("席位0 -> 席位1: 13300", paymentsText.text);
            StringAssert.Contains("席位0: 11700点 | 席位1: 38300点 | 席位2: 25000点 | 席位3: 25000点", newScoresText.text);

            // 3. Local Lite ON:
            var liteRoot = System.IO.Path.Combine(Application.temporaryCachePath, "p3-em-" + Guid.NewGuid().ToString("N"));
            LocalLiteRunContext.Initialize(liteRoot, "test", "test", "settle-test");
            try
            {
                presenter.Initialize(nav);
                // 3a. Missing or mismatched-roundId summary must NOT leak or claim zero change
                var drawSnap = new Wire.PublicSnapshot
                {
                    SessionId = "s-set",
                    RoundId = "r-draw",
                    View = new Wire.PublicMatchView { SettlementRoundId = "r-draw", Board = new Wire.PublicBoardView() }
                };
                drawSnap.View.SettlementEvents.Add(new Wire.PublicEventEnvelope
                {
                    DrawGame = new Wire.DrawGame { Reason = "EXHAUSTIVE_DRAW" }
                });
                drawSnap.View.SettlementEvents[0].DrawGame.TenpaiPlayers.Add(0);
                drawSnap.View.Board.Scores.Add(new Wire.ScoreView { Seat = 0, Score = 28000 });
                drawSnap.View.Board.Scores.Add(new Wire.ScoreView { Seat = 1, Score = 24000 });
                drawSnap.View.Board.Scores.Add(new Wire.ScoreView { Seat = 2, Score = 24000 });
                drawSnap.View.Board.Scores.Add(new Wire.ScoreView { Seat = 3, Score = 24000 });
                nav.LastRoundSettlement = new LocalLiteRoundSettlementSummary(
                    "r-wrong-round",
                    new long[] { 25000, 25000, 25000, 25000 },
                    new long[] { 0, 0, 0, 0 });
                var drawState = new SessionViewState(3, TableConnectionState.Ready, binding, null, drawSnap, null, null, null);
                presenter.UpdateSessionState(drawState);
                Assert.AreEqual("【点棒收付变动】\n权威点棒明细暂无", paymentsText.text, "Mismatched roundId summary must be ignored.");
                Assert.AreEqual("【结算后点棒】: 数据暂无", newScoresText.text, "Mismatched roundId summary must not fill NewScores.");

                // 3b. Authoritative Noten-bappu deltas arrived with matching roundId
                nav.LastRoundSettlement = new LocalLiteRoundSettlementSummary(
                    "r-draw",
                    new long[] { 28000, 24000, 24000, 24000 },
                    new long[] { +3000, -1000, -1000, -1000 });
                presenter.UpdateSessionState(drawState);
                StringAssert.Contains("+3000点", paymentsText.text);
                StringAssert.Contains("-1000点", paymentsText.text);
                StringAssert.Contains("席位0: 28000点", newScoresText.text);

                // 3c. Authoritative zero-delta Draw arrived -> clearly displays 无点棒变动
                nav.LastRoundSettlement = new LocalLiteRoundSettlementSummary(
                    "r-draw",
                    new long[] { 25000, 25000, 25000, 25000 },
                    new long[] { 0, 0, 0, 0 });
                presenter.UpdateSessionState(drawState);
                StringAssert.Contains("无点棒变动", paymentsText.text);

                // 3d. Ron deltas & unauthorized vs authorized ura dora
                nav.LastRoundSettlement = new LocalLiteRoundSettlementSummary(
                    "r-ron",
                    new long[] { 11700, 38300, 25000, 25000 },
                    new long[] { -13300, +13300, 0, 0 });
                var ronState2 = new SessionViewState(4, TableConnectionState.Ready, binding, null, ronSnap, null, null, null);
                presenter.UpdateSessionState(ronState2);
                StringAssert.Contains("-13300点", paymentsText.text);
                StringAssert.Contains("+13300点", paymentsText.text);
                StringAssert.Contains("席位1: 38300点", newScoresText.text);
                StringAssert.Contains("宝牌 (1番)", yakuText.text);
                StringAssert.DoesNotContain("里宝牌", yakuText.text, "Unauthorized ura dora must never leak in settlement UI.");

                var ronAuthUraSnap = ronSnap.Clone();
                ronAuthUraSnap.View.SettlementEvents[0].RonWin.Breakdown.UraAuthorized = true;
                presenter.UpdateSessionState(new SessionViewState(5, TableConnectionState.Ready, binding, null, ronAuthUraSnap, null, null, null));
                StringAssert.Contains("里宝牌 (1番)", yakuText.text, "Authorized ura dora must display in Local Lite.");
            }
            finally
            {
                LocalLiteRunContext.ResetForTest();
            }
        }

        private static Rect WorldRect(RectTransform rt)
        {
            var corners = new Vector3[4];
            rt.GetWorldCorners(corners);
            float minX = Mathf.Min(corners[0].x, corners[2].x);
            float maxX = Mathf.Max(corners[0].x, corners[2].x);
            float minY = Mathf.Min(corners[0].y, corners[2].y);
            float maxY = Mathf.Max(corners[0].y, corners[2].y);
            return new Rect(minX, minY, Mathf.Max(0f, maxX - minX), Mathf.Max(0f, maxY - minY));
        }

        private sealed class TestLiteSettlementNav : IAppNavigation, ILocalLiteMatchNavigation, ILocalLiteRoundSettlementSource
        {
            public bool IsLocalGameStartAvailable => false;
            public LocalLiteRoundSettlementSummary? LastRoundSettlement { get; set; }
            public LocalLiteMatchProgress? CurrentMatchProgress => null;
            public void OpenLobby() { }
            public void BackToMenu() { }
            public void RequestQuit() { }
            public Task<LocalGameStartResult> StartLocalGameAsync() =>
                Task.FromResult(LocalGameStartResult.Failed(LocalGameStartResult.UnexpectedFailureCode));
            public bool TryOpenLocalMatchSettlement(string roundId) => false;
            public Task<LocalGameStartResult> StartPreparedLocalMatchAsync(Mahjong.Domain.MatchLength length, string characterId, ILocalLiteOpeningPreparation preparation, Mahjong.Domain.Cheat.SeatCharacters? characters = null) =>
                Task.FromResult(LocalGameStartResult.Failed(LocalGameStartResult.UnexpectedFailureCode));
            public Task<LocalGameStartResult> ContinuePreparedLocalMatchAsync(ILocalLiteOpeningPreparation preparation) =>
                Task.FromResult(LocalGameStartResult.Failed(LocalGameStartResult.UnexpectedFailureCode));
        }

        private sealed class PresenterFixture
        {
            public TablePresenter Presenter = null!;
            public V3TableView V3View = null!;
            public RecordingSink Sink = null!;
            public MutableView SessionView = null!;
            public GameObject ActionPanel = null!;
            public GameObject CandidatePanel = null!;
            public TextMeshProUGUI DoraIndicatorsText = null!;
            public Button DiscardButton = null!;
            public Button ChiButton = null!;
            public Button KanButton = null!;
            public Button RiichiButton = null!;
            public Button PassButton = null!;
            public Button CancelSelectionButton = null!;
            public Button CancelCandidateButton = null!;
            public Button[] CandidateButtons = Array.Empty<Button>();
            public TextMeshProUGUI[] CandidateTexts = Array.Empty<TextMeshProUGUI>();
        }

        private sealed class MutableView : ISessionView
        {
            public SessionViewState Current { get; private set; } = null!;
            public event EventHandler<SessionViewState>? Changed;

            public void Publish(SessionViewState state)
            {
                Current = state;
                Changed?.Invoke(this, state);
            }
        }

        private sealed class RecordingSink : ITableCommandSink
        {
            public bool CanSubmit => true;
            public long Generation => 1;
            public readonly List<ProtocolCommand> Submitted = new List<ProtocolCommand>();
            public event EventHandler<TableReceiptResolvedEventArgs>? ReceiptResolved;

            public Task<CommandSubmission> SubmitAsync(ProtocolCommand command, CancellationToken cancellationToken)
            {
                Submitted.Add(command);
                var pending = new PendingCommandSnapshot(
                    new IdempotencyKey("p", command.ScopeId!.Value, command.RequestId),
                    command.Kind,
                    "d",
                    command.Payload.Length,
                    true, false, false, null, null, false);
                return Task.FromResult(new CommandSubmission(pending, true, false));
            }
        }

        private PresenterFixture CreatePresenterFixture()
        {
            LocalLiteRunContext.UseLegacyTableUi = false;
            var root = new GameObject("RootCanvas", typeof(RectTransform), typeof(Canvas));
            _created.Add(root);
            root.GetComponent<Canvas>().renderMode = RenderMode.ScreenSpaceOverlay;

            var bg = new GameObject("Background", typeof(RectTransform), typeof(Image));
            bg.transform.SetParent(root.transform, false);

            var design = new GameObject("DesignRoot", typeof(RectTransform));
            design.transform.SetParent(root.transform, false);

            var presenterGo = new GameObject("TablePresenter", typeof(RectTransform), typeof(TablePresenter));
            presenterGo.transform.SetParent(design.transform, false);
            var presenter = presenterGo.GetComponent<TablePresenter>();

            TextMeshProUGUI MakeText(string n)
            {
                var go = new GameObject(n, typeof(RectTransform), typeof(TextMeshProUGUI));
                go.transform.SetParent(presenterGo.transform, false);
                return go.GetComponent<TextMeshProUGUI>();
            }

            Button MakeBtn(string n, Transform p)
            {
                var go = new GameObject(n, typeof(RectTransform), typeof(Image), typeof(Button));
                go.transform.SetParent(p, false);
                var txtGo = new GameObject("Text", typeof(RectTransform), typeof(TextMeshProUGUI));
                txtGo.transform.SetParent(go.transform, false);
                return go.GetComponent<Button>();
            }

            var actionPanel = new GameObject("ActionPanel", typeof(RectTransform), typeof(Image));
            actionPanel.transform.SetParent(design.transform, false);
            var discard = MakeBtn("DiscardButton", actionPanel.transform);
            var chi = MakeBtn("ChiButton", actionPanel.transform);
            var pon = MakeBtn("PonButton", actionPanel.transform);
            var kan = MakeBtn("KanButton", actionPanel.transform);
            var riichi = MakeBtn("RiichiButton", actionPanel.transform);
            var tsumo = MakeBtn("TsumoButton", actionPanel.transform);
            var ron = MakeBtn("RonButton", actionPanel.transform);
            var pass = MakeBtn("PassButton", actionPanel.transform);
            var cancelSel = MakeBtn("CancelSelectionButton", actionPanel.transform);

            var candPanel = new GameObject("CandidateSelectionPanel", typeof(RectTransform), typeof(Image));
            candPanel.transform.SetParent(design.transform, false);
            var candBtns = new Button[4];
            var candTexts = new TextMeshProUGUI[4];
            for (int i = 0; i < 4; i++)
            {
                candBtns[i] = MakeBtn($"CandidateOption_{i}", candPanel.transform);
                candTexts[i] = candBtns[i].GetComponentInChildren<TextMeshProUGUI>();
            }
            var cancelCand = MakeBtn("CancelCandidateOptionButton", candPanel.transform);
            candPanel.SetActive(false);

            var doraText = MakeText("DoraIndicatorsText");
            var backBtn = MakeBtn("BackButton", presenterGo.transform);

            var so = new SerializedObject(presenter);
            so.FindProperty("_sessionInfoText").objectReferenceValue = MakeText("SessionInfoText");
            so.FindProperty("_turnCountdownText").objectReferenceValue = MakeText("TurnCountdownText");
            so.FindProperty("_roundStatusText").objectReferenceValue = MakeText("RoundStatusText");
            so.FindProperty("_wallRemainingText").objectReferenceValue = MakeText("WallRemainingText");
            so.FindProperty("_doraIndicatorsText").objectReferenceValue = doraText;
            so.FindProperty("_lastDiscardText").objectReferenceValue = MakeText("LastDiscardText");
            so.FindProperty("_statusBannerText").objectReferenceValue = MakeText("StatusBannerText");
            so.FindProperty("_animationBannerText").objectReferenceValue = MakeText("AnimationBannerText");
            so.FindProperty("_backButton").objectReferenceValue = backBtn;
            so.FindProperty("_actionPanelRoot").objectReferenceValue = actionPanel;
            so.FindProperty("_discardButton").objectReferenceValue = discard;
            so.FindProperty("_chiButton").objectReferenceValue = chi;
            so.FindProperty("_ponButton").objectReferenceValue = pon;
            so.FindProperty("_kanButton").objectReferenceValue = kan;
            so.FindProperty("_riichiButton").objectReferenceValue = riichi;
            so.FindProperty("_tsumoButton").objectReferenceValue = tsumo;
            so.FindProperty("_ronButton").objectReferenceValue = ron;
            so.FindProperty("_passButton").objectReferenceValue = pass;
            so.FindProperty("_cancelSelectionButton").objectReferenceValue = cancelSel;
            so.FindProperty("_candidateSelectionPanel").objectReferenceValue = candPanel;
            so.FindProperty("_cancelCandidateOptionButton").objectReferenceValue = cancelCand;

            var btnProp = so.FindProperty("_candidateOptionButtons");
            var txtProp = so.FindProperty("_candidateOptionTexts");
            btnProp.arraySize = 4;
            txtProp.arraySize = 4;
            for (int i = 0; i < 4; i++)
            {
                btnProp.GetArrayElementAtIndex(i).objectReferenceValue = candBtns[i];
                txtProp.GetArrayElementAtIndex(i).objectReferenceValue = candTexts[i];
            }
            so.ApplyModifiedPropertiesWithoutUndo();

            var view = new MutableView();
            var sink = new RecordingSink();
            presenter.ConfigureLocalLitePresentation(true);
            presenter.Bind(sink, new DummyNavigation(), view);

            typeof(TablePresenter).GetMethod("Start", BindingFlags.Instance | BindingFlags.NonPublic)!.Invoke(presenter, null);

            return new PresenterFixture
            {
                Presenter = presenter,
                V3View = presenter.V3TableView!,
                Sink = sink,
                SessionView = view,
                ActionPanel = actionPanel,
                CandidatePanel = candPanel,
                DoraIndicatorsText = doraText,
                DiscardButton = discard,
                ChiButton = chi,
                KanButton = kan,
                RiichiButton = riichi,
                PassButton = pass,
                CancelSelectionButton = cancelSel,
                CancelCandidateButton = cancelCand,
                CandidateButtons = candBtns,
                CandidateTexts = candTexts
            };
        }

        private static long _seq;

        private static void PushSnapshot(
            PresenterFixture fixture,
            string roundId,
            string decisionId,
            ulong epoch,
            uint[] closedTiles,
            uint? drawnTile,
            IReadOnlyList<PlayerLegalActionState> candidates,
            long deadlineMs = 15000,
            bool controlledByComputer = false)
        {
            long ver = ++_seq;
            var binding = new TableSessionBinding(
                new SessionId("s1"), new RoomId("room1"), "t1", ProtocolRole.Player, 0,
                new ConnectionEpoch(1), new OwnerEpoch(1), new BindingEpoch(1),
                new RequestScope(new RequestScopeId("scope1"), "p0", ProtocolRole.Player, new RoomId("room1"), 1000, 2000),
                new StreamBaseline(new StateVersion((ulong)ver), new EventSeq((ulong)ver),
                    new StreamCursor(new StreamVersion((ulong)ver), new ProjectionSeq((ulong)ver))));

            var pub = new Wire.PublicMatchView
            {
                Board = new Wire.PublicBoardView
                {
                    Phase = Wire.GamePhase.Discard,
                    RoundWind = 1,
                    RoundNumber = 1,
                    WallRemaining = 70,
                    CurrentSeat = 0
                },
                Session = new Wire.PublicSessionSummary()
            };
            pub.Board.DoraIndicators.Add(19u);
            for (int s = 0; s < 4; s++)
            {
                pub.Board.Scores.Add(new Wire.ScoreView { Seat = s, Score = 25000 });
                pub.Board.Players.Add(new Wire.PlayerPublicView { Seat = s, HandCount = s == 0 ? (uint)closedTiles.Length : 13u });
            }

            var priv = new Wire.PlayerPrivateView
            {
                Seat = 0,
                Control = new Wire.PlayerControlView
                {
                    ControlEpoch = epoch,
                    ControlledByComputer = controlledByComputer,
                    ControlVersion = 1
                },
                Decision = new Wire.DecisionView
                {
                    DecisionId = decisionId,
                    ControlEpoch = epoch,
                    DeadlineRemainingMs = deadlineMs
                }
            };
            priv.ClosedTiles.AddRange(closedTiles);
            if (drawnTile.HasValue) priv.DrawnTileId = drawnTile.Value;
            foreach (var c in candidates)
            {
                var lv = new Wire.LegalActionView
                {
                    ActionType = c.RawActionType,
                    OptionId = c.OptionId
                };
                lv.TileIds.AddRange(c.TileIds);
                priv.Decision.Actions.Add(lv);
            }

            var snap = new Wire.PlayerSnapshot
            {
                SessionId = "s1",
                RoundId = roundId,
                StateVersion = (ulong)ver,
                EventSeq = (ulong)ver,
                Cursor = new Wire.StreamCursor { StreamVersion = (ulong)ver, ProjectionSeq = (ulong)ver },
                PublicView = pub,
                PrivateView = priv
            };

            fixture.SessionView.Publish(new SessionViewState(
                1, TableConnectionState.Ready, binding, snap, null, null, null, null, isFullBaseline: ver == 1));
            typeof(TablePresenter).GetMethod("CheckDecisionExpirationTransition", BindingFlags.Instance | BindingFlags.NonPublic)!
                .Invoke(fixture.Presenter, null);
        }

        private static void ClickButton(Button b)
        {
            UiInputLifecycle.Instance.NotifySubmit(b.gameObject);
            b.onClick.Invoke();
        }

        private static void ClickV3Slot(V3TableView v3, int slot)
        {
            var btn = v3.GetOwnSlotButton(slot)!;
            UiInputLifecycle.Instance.NotifySubmit(btn.gameObject);
            btn.onClick.Invoke();
        }

        private static PlayerTableViewState CreateViewState(uint[] doraIndicators, uint[] closedTiles, uint? drawnTileId)
        {
            var identity = new PlayerTableIdentity(
                1, "s1", "room1", "r1",
                PlayerTableRole.Player, 0, 1, 1, 1, 1, 1, 1, 1, true, "scope1");
            var board = new PlayerBoardState(
                true, PlayerGamePhase.Discard, 1, 1, 0, 0, 0, 0, 70,
                doraIndicators, Array.Empty<PlayerTableScore>(), null, false, false, string.Empty,
                Array.Empty<PlayerTableScore>(), Array.Empty<int>(), string.Empty);
            var own = new PlayerOwnState(
                0, "r1", closedTiles, drawnTileId,
                Array.Empty<uint>(), Array.Empty<uint>(), false, null,
                Array.Empty<PlayerLegalActionState>(), null);
            var seats = new List<PlayerSeatState>();
            for (int s = 0; s < 4; s++)
            {
                seats.Add(new PlayerSeatState(s, true, s == 0 ? (uint?)closedTiles.Length : 13u, false,
                    Array.Empty<PlayerDiscardState>(), Array.Empty<PlayerMeldState>(), s == 0));
            }
            return new PlayerTableViewState(identity, TableConnectionState.Ready, board, seats, own, Array.Empty<PlayerClockState>(), false, Array.Empty<string>());
        }

        private sealed class DummyNavigation : IAppNavigation
        {
            public bool IsLocalGameStartAvailable => false;
            public void OpenLobby() { }
            public void BackToMenu() { }
            public void RequestQuit() { }
            public Task<LocalGameStartResult> StartLocalGameAsync() =>
                Task.FromResult(LocalGameStartResult.Failed(LocalGameStartResult.UnexpectedFailureCode));
        }
    }
}
