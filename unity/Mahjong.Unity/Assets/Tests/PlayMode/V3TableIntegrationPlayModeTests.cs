#nullable enable
using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Runtime.ExceptionServices;
using System.Threading;
using System.Threading.Tasks;
using Mahjong.Client;
using Mahjong.Contracts;
using Mahjong.Domain;
using Mahjong.Unity.App;
using Mahjong.Unity.Spectator;
using Mahjong.Unity.Table;
using Mahjong.Unity.UI;
using Mahjong.Unity.UI.Prototype;
using Mahjong.Unity.UI.Session;
using NUnit.Framework;
using TMPro;
using UnityEngine;
using UnityEngine.EventSystems;
using UnityEngine.SceneManagement;
using UnityEngine.TestTools;
using UnityEngine.UI;

namespace Mahjong.Unity.Tests.PlayMode
{
    public sealed class V3TableIntegrationPlayModeTests
    {
        private static string NewShortRoot(string tag)
        {
            string dir = Path.GetFullPath(Path.Combine("build", "v3-pm-" + tag + "-" + Guid.NewGuid().ToString("N").Substring(0, 8)));
            Directory.CreateDirectory(dir);
            return dir;
        }

        private static string GetScreenshotDir()
        {
            string? envDir = Environment.GetEnvironmentVariable("V3_SCREENSHOT_DIR");
            if (!string.IsNullOrEmpty(envDir))
            {
                Directory.CreateDirectory(envDir);
                return envDir;
            }

            string dir = Path.GetFullPath(Path.Combine("build", "v3-playmode-screenshots"));
            Directory.CreateDirectory(dir);
            return dir;
        }

        [UnityTest]
        public IEnumerator G2LocalLite_EntersV3TableByDefault_RefreshesFromProjection_SupportsFallback_AndScalesAcrossAspectRatios()
        {
            string root = NewShortRoot("lite");
            string shotDir = GetScreenshotDir();
            LocalLiteRunContext.ResetForTest();
            LocalLiteRunContext.Initialize(Path.Combine(root, "lite-run"), "test", "test", "v3-phase1-playmode");
            DestroyExistingAppRoot();

            var app = AppRoot.EnsureInitialized(new AppConfig
            {
                localLiteMode = true,
                localLiteDataRoot = root,
                pumpBarrierTimeoutMs = 5000,
                closeTimeoutMs = 5000,
                cancelObservationMs = 50
            }, null, root);
            if (app.Composition.ChannelFactory is LocalTableChannelFactory localFactory)
            {
                // Deterministic legal local match seed via standard Menu -> PlayButton -> OpeningChoiceConfirm entry.
                localFactory.LiteDeterministicSeedForTest = 20261216;
            }

            ExceptionDispatchInfo? failure = null;
            IEnumerator body = RunG2LocalLiteIntegrationBody(app, shotDir);
            while (true)
            {
                object? current;
                try
                {
                    if (!body.MoveNext()) break;
                    current = body.Current;
                }
                catch (Exception ex)
                {
                    failure = ExceptionDispatchInfo.Capture(ex);
                    break;
                }
                yield return current;
            }

            yield return CleanupApp(app, "V3_PM_END");
            failure?.Throw();
        }

        private static IEnumerator RunG2LocalLiteIntegrationBody(AppRoot app, string shotDir)
        {
            Task<bool> menuTask = app.Router.LoadAsync(SceneId.Menu);
            yield return WaitTask(menuTask, 30f);
            Assert.IsTrue(menuTask.Result, "Menu scene must load.");
            yield return null;

                ClickSceneButton("LocalLiteTestButton");
                yield return null;
                ClickSceneButton("LocalLiteScenario-riichi");

                float deadline = Time.realtimeSinceStartup + 30f;
                while (Time.realtimeSinceStartup < deadline && app.Router.CurrentScene != SceneId.Table)
                    yield return null;
                Assert.AreEqual(SceneId.Table, app.Router.CurrentScene, "Table scene must load.");

                TablePresenter? presenter = null;
                deadline = Time.realtimeSinceStartup + 30f;
                while (Time.realtimeSinceStartup < deadline)
                {
                    presenter = UnityEngine.Object.FindFirstObjectByType<TablePresenter>();
                    if (presenter != null && presenter.LatestView?.Own != null && presenter.LatestView.Board.HasData)
                        break;
                    yield return null;
                }
                Assert.IsNotNull(presenter, "TablePresenter must exist.");
                Assert.IsNotNull(presenter!.LatestView, "Initial confirmed projection must be rendered.");
                yield return null;
                Canvas.ForceUpdateCanvases();

                // 1. Default V3 felt, perspective, own hand, and central compass active; old seat/hand/compass hidden.
                Assert.IsTrue(presenter.IsV3TableActive, "V3 table must be active by default in G2 Local Lite.");
                V3TableView? v3 = presenter.V3TableView;
                Assert.IsNotNull(v3);
                Assert.IsNotNull(v3!.FeltImage?.sprite, "V3 felt sprite must be loaded.");
                Assert.IsNotNull(v3.Graphic);
                Assert.IsTrue(v3.Graphic!.Perspective, "Table perspective must be enabled by default.");
                Assert.IsTrue(v3.Graphic.RenderOwnHand, "V3TableGraphic must render own hand by default in Phase 2.");
                Assert.IsFalse(v3.Graphic.raycastTarget, "V3TableGraphic must not intercept clicks.");
                Assert.IsFalse(v3.FeltImage!.raycastTarget, "V3FeltBackground must not intercept clicks.");

                Assert.IsFalse(GameObject.Find("RoundStatusText")?.activeSelf ?? false, "Legacy RoundStatusText must be hidden when V3 is active.");
                Assert.IsFalse(GameObject.Find("WallRemainingText")?.activeSelf ?? false, "Legacy WallRemainingText must be hidden when V3 is active.");
                Assert.IsFalse(GameObject.Find("OwnHandPanel")?.activeInHierarchy ?? false, "Legacy OwnHandPanel must be hidden when V3 own hand is active.");
                for (int i = 0; i < 4; i++)
                {
                    var seatGo = presenter.transform.Find($"Seat_{i}")?.gameObject;
                    if (seatGo != null) Assert.IsFalse(seatGo.activeSelf, $"Legacy Seat_{i} must be hidden when V3 is active.");
                }

                // 2. Compass labels match real initial projection.
                PlayerTableViewState initialView = presenter.LatestView!;
                Assert.AreEqual(PlayerTableV3Mapper.FormatRoundName(initialView.Board.RoundWind, initialView.Board.RoundNumber), v3.RoundLabel!.text);
                Assert.AreEqual($"余 {initialView.Board.WallRemaining}", v3.RemainingLabel!.text);
                Assert.IsTrue(v3.RiichiSticksLabel!.text == $"×{initialView.Board.RiichiSticks}" || v3.RiichiSticksLabel.text == $"x{initialView.Board.RiichiSticks}");
                Assert.IsTrue(v3.HonbaLabel!.text == $"×{initialView.Board.Honba}" || v3.HonbaLabel.text == $"x{initialView.Board.Honba}");

                int ownSeat = PlayerTableV3Mapper.ResolveOwnSeat(initialView);
                for (int s = 0; s < 4; s++)
                {
                    int abs = PlayerTableV3Mapper.MapRelativeSeatToAbsolute(ownSeat, s);
                    int wind = PlayerTableV3Mapper.ComputeSeatWind(abs, initialView.Board.DealerSeat);
                    Assert.AreEqual(V3TableRenderState.Winds[wind].ToString(), v3.WindLabels[s].text);
                }

                Canvas canvas = presenter.GetComponentInParent<Canvas>();
                Assert.IsNotNull(canvas);

                // Wait for own discard decision or draw confirmation if needed, then verify live click & state refresh.
                deadline = Time.realtimeSinceStartup + 20f;
                while (Time.realtimeSinceStartup < deadline && presenter.LatestView?.Own?.Decision == null)
                    yield return null;
                Assert.IsNotNull(presenter.LatestView?.Own?.Decision, "Expected an active player decision.");
                yield return null;
                Canvas.ForceUpdateCanvases();

                int initialDiscardCount = presenter.LatestView!.Seat(ownSeat)!.Discards.Count;
                uint initialWall = presenter.LatestView.Board.WallRemaining;

                Assert.IsNotNull(v3.Graphic.canvasRenderer, "V3ContinuousTileMesh must have a CanvasRenderer.");
                Assert.AreNotEqual(Texture2D.whiteTexture, v3.Graphic.mainTexture, "V3TableGraphic must pack the 37-tile face atlas.");

                // Require the fixed opening to have discardable own tiles, drawn tile, V3 slots, and active CheatPanel (fail loudly otherwise).
                var handPanel = presenter.transform.Find("OwnHandPanel");
                Assert.IsNotNull(handPanel, "OwnHandPanel must exist in scene hierarchy.");
                Assert.IsFalse(handPanel!.gameObject.activeInHierarchy, "Legacy OwnHandPanel must be inactive when V3 own hand is active.");
                var firstTileBtn = handPanel.Find("HandTile_0")?.GetComponent<Button>();
                Assert.IsNotNull(firstTileBtn, "HandTile_0 must exist for fallback.");
                Assert.IsFalse(firstTileBtn!.gameObject.activeInHierarchy, "Legacy HandTile_0 must be inactive in V3 mode.");
                Assert.IsTrue(HasAction(presenter.LatestView!.Own!.Decision, PlayerActionKind.DiscardTile),
                    "Fixed legal opening scenario must expose DiscardTile candidates.");
                Assert.IsTrue(presenter.LatestView.Own.DrawnTileId.HasValue,
                    "Fixed opening scenario must include an active drawn tile.");

                var drawnBtn = handPanel.Find("DrawnTile")?.GetComponent<Button>();
                Assert.IsNotNull(drawnBtn, "DrawnTile must exist for fallback.");
                Assert.IsFalse(drawnBtn!.gameObject.activeInHierarchy, "Legacy DrawnTile must be inactive in V3 mode.");

                Assert.AreEqual(14, v3.ActiveOwnSlotCount, "V3 must activate 13 closed slots + 1 drawn slot.");
                Button? v3Slot0 = v3.GetOwnSlotButton(0);
                Button? v3DrawnSlot = v3.GetOwnSlotButton(13);
                Assert.IsNotNull(v3Slot0);
                Assert.IsNotNull(v3DrawnSlot);
                Assert.IsTrue(v3Slot0!.gameObject.activeInHierarchy);
                Assert.IsTrue(v3DrawnSlot!.gameObject.activeInHierarchy);

                // Verify CheatPanel & interactive controls are active and clickable before aspect-ratio checks.
                GameObject? cheatPanel = GameObject.Find("CheatPanel");
                Assert.IsNotNull(cheatPanel, "CheatPanel must exist in fixed G2 Local Lite match.");
                Assert.IsTrue(cheatPanel!.activeInHierarchy, "CheatPanel must be visible in fixed opening.");
                Vector2 v3CheatPanelPos = ((RectTransform)cheatPanel.transform).anchoredPosition;
                Vector2 v3CheatPanelSize = ((RectTransform)cheatPanel.transform).sizeDelta;

                int candidateIndex = FindFirstDiscardableDisplayedIndex(presenter);
                Assert.GreaterOrEqual(candidateIndex, 0, "At least one displayed tile must be discardable in fixed opening.");
                Button v3TileBtn = v3.GetOwnSlotButton(candidateIndex)!;
                Assert.IsNotNull(v3TileBtn);
                AssertV3ContinuousStandingTwoToneCaps(v3.Graphic);
                AssertLivePolygonOutlineHitAndMiss(canvas, v3, presenter);

                RaycastAndClick(canvas, v3TileBtn.gameObject);
                yield return null;
                Assert.IsTrue(presenter.InteractionState.Selection.HasSelection, "V3 hand slot click must select tile without V3 interception.");
                Assert.AreEqual(candidateIndex, v3.CurrentState!.Selected, "V3 selected slot must lift.");
                AssertLiftedTileOutlineHitAndVacatedMiss(canvas, v3, candidateIndex);

                // Switch selection to drawn tile via slanted cap edge if discardable, then cancel selection.
                if (HasDiscardCandidate(presenter.LatestView, presenter.LatestView.Own.DrawnTileId.Value))
                {
                    RaycastSlantedDrawnCapAndClick(canvas, v3);
                    yield return null;
                    Assert.AreEqual(13, v3.CurrentState!.Selected, "Clicking drawn slanted top cap must switch selection lift to slot 13.");
                }

                Button cancelBtn = GameObject.Find("CancelSelectionButton")!.GetComponent<Button>();
                RaycastAndClick(canvas, cancelBtn.gameObject);
                yield return null;
                Assert.IsFalse(presenter.InteractionState.Selection.HasSelection, "CancelSelection must clear selection.");
                Assert.AreEqual(-1, v3.CurrentState!.Selected, "V3 selected slot must drop back down.");

                // Re-select candidate tile before capturing aspect ratio screenshots.
                RaycastAndClick(canvas, v3TileBtn.gameObject);
                yield return null;
                Assert.AreEqual(candidateIndex, v3.CurrentState!.Selected);

                AssertAllV3ButtonsHitTestInLiveCanvas(canvas);

                // Capture & validate 1280x720 (no wall overlap, all controls hit-testable)
                AssertAndCaptureAspectRatio(canvas, presenter, v3, 1280, 720, Path.Combine(shotDir, "01-lite-v3-1280x720.png"));

                // Wait out double-click window (>0.4s) then perform two rapid clicks to commit discard.
                yield return new WaitForSecondsRealtime(0.45f);
                RaycastAndClick(canvas, v3TileBtn.gameObject);
                yield return null;
                RaycastAndClick(canvas, v3TileBtn.gameObject);
                float waitDiscard = Time.realtimeSinceStartup + 15f;
                while (Time.realtimeSinceStartup < waitDiscard &&
                       presenter.LatestView!.Seat(ownSeat)!.Discards.Count == initialDiscardCount)
                {
                    yield return null;
                }
                Assert.Greater(presenter.LatestView!.Seat(ownSeat)!.Discards.Count, initialDiscardCount, "Real V3 discard must succeed.");
                yield return null;
                Canvas.ForceUpdateCanvases();
                Assert.AreEqual(presenter.LatestView.Seat(ownSeat)!.Discards.Count, v3.CurrentState!.Public[0].River.Count,
                    "V3 bottom river must refresh live from projection.");
                Assert.AreEqual($"余 {presenter.LatestView.Board.WallRemaining}", v3.RemainingLabel!.text,
                    "V3 compass remaining tiles must refresh live.");
                Assert.LessOrEqual(presenter.LatestView.Board.WallRemaining, initialWall);

                // 3. Aspect ratio scaling, text fit & wall/control non-overlap verification
                AssertAndCaptureAspectRatio(canvas, presenter, v3, 1024, 768, Path.Combine(shotDir, "02-lite-v3-1024x768.png"));
                AssertAndCaptureAspectRatio(canvas, presenter, v3, 2560, 1080, Path.Combine(shotDir, "03-lite-v3-2560x1080.png"));
                AssertAndCaptureAspectRatio(canvas, presenter, v3, 1920, 1080, Path.Combine(shotDir, "04-lite-v3-1920x1080.png"));

                // 4. Fallback to original UI via toggle button click and back to V3
                Button? toggle = presenter.UiModeToggleButton;
                Assert.IsNotNull(toggle, "LocalLiteUiToggleButton must exist.");
                RaycastAndClick(canvas, toggle!.gameObject);
                yield return null;
                Canvas.ForceUpdateCanvases();

                Assert.IsFalse(presenter.IsV3TableActive, "Clicking fallback toggle must disable V3 table.");
                Assert.IsFalse(v3.gameObject.activeSelf, "V3TableRoot must be inactive after fallback.");
                Assert.IsTrue(handPanel.gameObject.activeInHierarchy, "Legacy OwnHandPanel must reappear after fallback.");
                Assert.IsTrue(firstTileBtn.gameObject.activeInHierarchy, "Legacy HandTile_0 must reappear after fallback.");
                Assert.IsTrue(presenter.transform.Find("Seat_0")!.gameObject.activeSelf, "Legacy Seat_0 must reappear after fallback.");
                Assert.IsTrue(presenter.transform.Find("RoundStatusText")!.gameObject.activeSelf, "Legacy RoundStatusText must reappear after fallback.");
                Assert.IsFalse(firstTileBtn.transform.Find("V3TileTopBackEdge")?.gameObject.activeSelf ?? false,
                    "Legacy fallback must hide V3TileTopBackEdge.");
                Assert.IsFalse(firstTileBtn.transform.Find("V3TileTopFrontEdge")?.gameObject.activeSelf ?? false,
                    "Legacy fallback must hide V3TileTopFrontEdge.");
                Assert.IsFalse(drawnBtn.transform.Find("V3TileTopBackEdge")?.gameObject.activeSelf ?? false,
                    "Legacy fallback must hide DrawnTile V3TileTopBackEdge.");
                Assert.AreNotEqual(v3CheatPanelSize, ((RectTransform)cheatPanel.transform).sizeDelta,
                    "Fallback must restore original CheatPanel size.");
                CaptureViewportToPng(canvas, 1280, 720, Path.Combine(shotDir, "05-lite-fallback-legacy.png"));

                RaycastAndClick(canvas, toggle.gameObject);
                yield return null;
                Canvas.ForceUpdateCanvases();
                Assert.IsTrue(presenter.IsV3TableActive, "Clicking toggle again must return to V3 table.");
                Assert.IsFalse(handPanel.gameObject.activeInHierarchy, "Returning to V3 must hide legacy OwnHandPanel.");
                Assert.IsTrue(v3.Graphic.RenderOwnHand, "Returning to V3 must re-enable V3 own hand.");
                Assert.AreEqual(v3CheatPanelPos, ((RectTransform)cheatPanel.transform).anchoredPosition,
                    "Returning to V3 must reapply non-overlapping CheatPanel position.");
        }

        [UnityTest]
        public IEnumerator G2LocalLite_V3OwnHand_DuplicatesRedFiveSortPostMeldTsumogiriAndFullRound()
        {
            string root = NewShortRoot("fullround");
            string shotDir = GetScreenshotDir();
            LocalLiteRunContext.ResetForTest();
            LocalLiteRunContext.Initialize(Path.Combine(root, "lite-run"), "test", "test", "v3-phase2-playmode");
            DestroyExistingAppRoot();

            var app = AppRoot.EnsureInitialized(new AppConfig
            {
                localLiteMode = true,
                localLiteDataRoot = root,
                pumpBarrierTimeoutMs = 5000,
                closeTimeoutMs = 5000,
                cancelObservationMs = 50
            }, null, root);
            if (app.Composition.ChannelFactory is LocalTableChannelFactory localFactory)
            {
                // Deterministic legal local match seed via standard Menu -> PlayButton -> OpeningChoiceConfirm entry.
                localFactory.LiteDeterministicSeedForTest = 20261216;
            }

            ExceptionDispatchInfo? failure = null;
            IEnumerator body = RunPhase2OwnHandAndFullRoundBody(app, shotDir);
            while (true)
            {
                object? current;
                try
                {
                    if (!body.MoveNext()) break;
                    current = body.Current;
                }
                catch (Exception ex)
                {
                    failure = ExceptionDispatchInfo.Capture(ex);
                    break;
                }
                yield return current;
            }

            yield return CleanupApp(app, "V3_PM_P2_END");
            failure?.Throw();
        }

        private static IEnumerator RunPhase2OwnHandAndFullRoundBody(AppRoot app, string shotDir)
        {
            // Part A: Play through a real LocalLite match from Menu -> PlayButton -> OpeningChoiceConfirm -> V3 Table -> RoundEnd -> Settlement
            Task<bool> menuTask = app.Router.LoadAsync(SceneId.Menu);
            yield return WaitTask(menuTask, 30f);
            Assert.IsTrue(menuTask.Result);
            yield return null;
            Canvas.ForceUpdateCanvases();

            Button? playBtn = GameObject.Find("PlayButton")?.GetComponent<Button>();
            Assert.IsNotNull(playBtn);
            Canvas menuCanvas = playBtn!.GetComponentInParent<Canvas>();
            RaycastAndClick(menuCanvas, playBtn.gameObject);
            yield return null;

            float deadline = Time.realtimeSinceStartup + 15f;
            GameObject? confirmGo = null;
            while (Time.realtimeSinceStartup < deadline)
            {
                confirmGo = GameObject.Find("OpeningChoiceConfirm");
                if (confirmGo != null && confirmGo.activeInHierarchy) break;
                yield return null;
            }
            Assert.IsNotNull(confirmGo, "Opening preparation dialog must appear.");
            Canvas dlgCanvas = confirmGo!.GetComponentInParent<Canvas>();
            RaycastAndClick(dlgCanvas, confirmGo);

            deadline = Time.realtimeSinceStartup + 45f;
            while (Time.realtimeSinceStartup < deadline && app.Router.CurrentScene != SceneId.Table)
                yield return null;
            Assert.AreEqual(SceneId.Table, app.Router.CurrentScene);

            TablePresenter? presenter = null;
            deadline = Time.realtimeSinceStartup + 30f;
            while (Time.realtimeSinceStartup < deadline)
            {
                presenter = UnityEngine.Object.FindFirstObjectByType<TablePresenter>();
                if (presenter != null && presenter.LatestView?.Own != null && presenter.LatestView.Board.HasData)
                    break;
                yield return null;
            }
            Assert.IsNotNull(presenter);
            yield return null;
            Canvas.ForceUpdateCanvases();
            V3TableView? v3 = presenter!.V3TableView;
            Assert.IsNotNull(v3);
            Assert.IsTrue(presenter.IsV3TableActive);
            Assert.IsTrue(v3!.Graphic!.RenderOwnHand);

            Canvas canvas = presenter.GetComponentInParent<Canvas>();
            int ownSeat = PlayerTableV3Mapper.ResolveOwnSeat(presenter.LatestView!);
            int confirmedDiscards = 0;
            int confirmedTsumogiri = 0;
            int confirmedTedashi = 0;
            int stepIndex = 0;
            string roundId = presenter.LatestView!.Identity.RoundId;
            SessionCoordinator? coordinator = app.Composition.SessionCoordinator;
            Assert.IsNotNull(coordinator, "Real SessionCoordinator must back LocalLite match.");

            var projectionMapper = new PlayerTableProjectionMapper(new SystemTableClientClock());
            var reconciler = new V3RoundActionReconciler();
            void OnReceipt(object? sender, TableReceiptResolvedEventArgs e)
            {
                reconciler.RecordReceipt(e);
            }
            void OnSessionChanged(object? sender, SessionViewState s)
            {
                PlayerTableViewState? proj = s.PlayerSnapshot != null ? projectionMapper.Project(s) : null;
                reconciler.RecordPublication(s, proj);
            }

            coordinator!.ReceiptResolved += OnReceipt;
            coordinator.Changed += OnSessionChanged;
            if (coordinator.Current != null)
            {
                OnSessionChanged(null, coordinator.Current);
            }
            try
            {
                string lastConfirmedDecisionId = string.Empty;
                string? activeDecisionSeenId = null;
                float decisionStallSince = Time.realtimeSinceStartup;
                float roundDeadline = Time.realtimeSinceStartup + 110f;

                while (Time.realtimeSinceStartup < roundDeadline)
                {
                    if (app.Router.CurrentScene == SceneId.Settlement) break;
                    PlayerTableViewState? view = presenter.LatestView;
                    if (view != null && (view.Board.Phase == PlayerGamePhase.RoundEnd || view.Board.Phase == PlayerGamePhase.MatchEnd))
                        break;

                    PlayerDecisionState? decision = view?.Own?.Decision;
                    if (decision == null ||
                        string.Equals(decision.DecisionId, lastConfirmedDecisionId, StringComparison.Ordinal) ||
                        presenter.InteractionState.Pending != null)
                    {
                        if (!string.Equals(activeDecisionSeenId, decision?.DecisionId, StringComparison.Ordinal))
                        {
                            activeDecisionSeenId = decision?.DecisionId;
                            decisionStallSince = Time.realtimeSinceStartup;
                        }
                        else if (Time.realtimeSinceStartup - decisionStallSince > 25f)
                        {
                            Assert.Fail(
                                $"[D-1-01] Decision progression stalled >25s. step={stepIndex}, discards={confirmedDiscards}, " +
                                $"phase={view?.Board.Phase}, wall={view?.Board.WallRemaining}, currentSeat={view?.Board.CurrentSeat}, " +
                                $"decisionId={decision?.DecisionId}, pending={presenter.InteractionState.Pending?.Intent.Kind}, " +
                                $"controlledByComputer={view?.Own?.Control?.ControlledByComputer}, scene={app.Router.CurrentScene}");
                        }
                        yield return null;
                        continue;
                    }

                    activeDecisionSeenId = decision.DecisionId;
                    decisionStallSince = Time.realtimeSinceStartup;

                    if (view!.Own!.Control != null && view.Own.Control.ControlledByComputer)
                    {
                        Assert.Fail(
                            $"[D-1-01] Control unexpectedly handed to computer during test loop at step={stepIndex}, decision={decision.DecisionId}.");
                    }

                    // Wait one frame so newly activated V3 slots/action buttons register depth >= 0 with GraphicRaycaster.
                    yield return null;
                    Canvas.ForceUpdateCanvases();
                    view = presenter.LatestView;
                    decision = view?.Own?.Decision;
                    if (decision == null ||
                        string.Equals(decision.DecisionId, lastConfirmedDecisionId, StringComparison.Ordinal) ||
                        presenter.InteractionState.Pending != null)
                    {
                        continue;
                    }

                    GameObject? tsumoGo = GameObject.Find("TsumoButton");
                    GameObject? ronGo = GameObject.Find("RonButton");
                    GameObject? passGo = GameObject.Find("PassButton");
                    GameObject? discardBtnGo = GameObject.Find("DiscardButton");

                    bool hasDraw = HasAction(decision, PlayerActionKind.DrawTile);
                    bool hasDiscard = HasAction(decision, PlayerActionKind.DiscardTile);

                    if (tsumoGo != null && tsumoGo.activeInHierarchy && tsumoGo.GetComponent<Button>()?.interactable == true)
                    {
                        RaycastAndClick(canvas, tsumoGo);
                        Assert.IsTrue(
                            reconciler.TryBeginAttempt(presenter, view, PlayerActionKind.DeclareTsumo, null, null, out var tsumoAttempt, out string beginFail),
                            $"Tsumo begin failed at decision={decision.DecisionId}: {beginFail}");
                        float ackEnd = Time.realtimeSinceStartup + 10f;
                        V3ReconciledActionEvidence? tsumoEv = null;
                        string? tsumoFail = null;
                        while (Time.realtimeSinceStartup < ackEnd)
                        {
                            if (reconciler.TryReconcile(tsumoAttempt!, presenter.LatestView, out tsumoEv, out tsumoFail) &&
                                presenter.InteractionState.Pending == null)
                                break;
                            if (!string.IsNullOrEmpty(tsumoFail)) break;
                            yield return null;
                        }
                        Assert.IsTrue(tsumoEv != null && string.IsNullOrEmpty(tsumoFail),
                            $"Tsumo reconcile failed (step={stepIndex}, dec={decision.DecisionId}): {tsumoFail ?? "TIMEOUT"}");
                        lastConfirmedDecisionId = decision.DecisionId;
                        stepIndex++;
                        yield return null;
                        continue;
                    }
                    if (ronGo != null && ronGo.activeInHierarchy && ronGo.GetComponent<Button>()?.interactable == true)
                    {
                        RaycastAndClick(canvas, ronGo);
                        Assert.IsTrue(
                            reconciler.TryBeginAttempt(presenter, view, PlayerActionKind.DeclareRon, null, null, out var ronAttempt, out string beginFail),
                            $"Ron begin failed at decision={decision.DecisionId}: {beginFail}");
                        float ackEnd = Time.realtimeSinceStartup + 10f;
                        V3ReconciledActionEvidence? ronEv = null;
                        string? ronFail = null;
                        while (Time.realtimeSinceStartup < ackEnd)
                        {
                            if (reconciler.TryReconcile(ronAttempt!, presenter.LatestView, out ronEv, out ronFail) &&
                                presenter.InteractionState.Pending == null)
                                break;
                            if (!string.IsNullOrEmpty(ronFail)) break;
                            yield return null;
                        }
                        Assert.IsTrue(ronEv != null && string.IsNullOrEmpty(ronFail),
                            $"Ron reconcile failed (step={stepIndex}, dec={decision.DecisionId}): {ronFail ?? "TIMEOUT"}");
                        lastConfirmedDecisionId = decision.DecisionId;
                        stepIndex++;
                        yield return null;
                        continue;
                    }
                    if (hasDraw && discardBtnGo != null && discardBtnGo.activeInHierarchy && discardBtnGo.GetComponent<Button>()?.interactable == true)
                    {
                        RaycastAndClick(canvas, discardBtnGo);
                        Assert.IsTrue(
                            reconciler.TryBeginAttempt(presenter, view, PlayerActionKind.DrawTile, null, null, out var drawAttempt, out string beginFail),
                            $"Draw confirm begin failed at decision={decision.DecisionId}: {beginFail}");
                        float ackEnd = Time.realtimeSinceStartup + 10f;
                        V3ReconciledActionEvidence? drawEv = null;
                        string? drawFail = null;
                        while (Time.realtimeSinceStartup < ackEnd)
                        {
                            if (reconciler.TryReconcile(drawAttempt!, presenter.LatestView, out drawEv, out drawFail) &&
                                presenter.InteractionState.Pending == null)
                                break;
                            if (!string.IsNullOrEmpty(drawFail)) break;
                            yield return null;
                        }
                        Assert.IsTrue(drawEv != null && string.IsNullOrEmpty(drawFail),
                            $"Draw confirm reconcile failed (step={stepIndex}, dec={decision.DecisionId}): {drawFail ?? "TIMEOUT"}");
                        lastConfirmedDecisionId = decision.DecisionId;
                        stepIndex++;
                        yield return null;
                        continue;
                    }
                    if (hasDiscard && view?.Own != null)
                    {
                        var displayed = GetDisplayedClosedTiles(presenter);
                        int slot = -1;
                        bool isTsumogiri = false;
                        if (confirmedDiscards % 2 == 1 && view.Own.DrawnTileId.HasValue && HasDiscardCandidate(view, view.Own.DrawnTileId.Value))
                        {
                            slot = displayed.Count;
                            isTsumogiri = true;
                        }
                        else
                        {
                            for (int i = 0; i < displayed.Count; i++)
                            {
                                if (HasDiscardCandidate(view, displayed[i])) { slot = i; break; }
                            }
                            if (slot < 0 && view.Own.DrawnTileId.HasValue && HasDiscardCandidate(view, view.Own.DrawnTileId.Value))
                            {
                                slot = displayed.Count;
                                isTsumogiri = true;
                            }
                        }
                        Assert.GreaterOrEqual(slot, 0, $"No valid discard slot found at decision={decision.DecisionId}");
                        uint expectedTileId = isTsumogiri ? view.Own.DrawnTileId!.Value : displayed[slot];

                        Button slotBtn = v3.GetOwnSlotButton(slot)!;
                        Assert.IsNotNull(slotBtn);
                        RaycastAndClick(canvas, slotBtn.gameObject);
                        yield return null;
                        Assert.AreEqual(slot, v3.CurrentState!.Selected, $"First click failed to lift slot {slot}");

                        RaycastAndClick(canvas, slotBtn.gameObject);
                        Assert.IsTrue(
                            reconciler.TryBeginAttempt(presenter, view, PlayerActionKind.DiscardTile, expectedTileId, isTsumogiri, out var discardAttempt, out string beginFail),
                            $"Discard begin failed (step={stepIndex}, slot={slot}, tile={expectedTileId}, dec={decision.DecisionId}): {beginFail}");

                        float ackEnd = Time.realtimeSinceStartup + 12f;
                        V3ReconciledActionEvidence? discardEv = null;
                        string? discardFail = null;
                        while (Time.realtimeSinceStartup < ackEnd)
                        {
                            if (reconciler.TryReconcile(discardAttempt!, presenter.LatestView, out discardEv, out discardFail) &&
                                presenter.InteractionState.Pending == null)
                                break;
                            if (!string.IsNullOrEmpty(discardFail)) break;
                            yield return null;
                        }
                        Assert.IsTrue(discardEv != null && string.IsNullOrEmpty(discardFail),
                            $"Discard reconcile failed (step={stepIndex}, tile={expectedTileId}, tsumogiri={isTsumogiri}, dec={decision.DecisionId}, req={discardAttempt!.ExpectedRequestId}): {discardFail ?? "TIMEOUT"}");

                        confirmedDiscards++;
                        if (isTsumogiri) confirmedTsumogiri++; else confirmedTedashi++;
                        lastConfirmedDecisionId = decision.DecisionId;
                        stepIndex++;
                        yield return null;
                        continue;
                    }
                    if (passGo != null && passGo.activeInHierarchy && passGo.GetComponent<Button>()?.interactable == true)
                    {
                        for (int passAttemptIdx = 0; passAttemptIdx < 3; passAttemptIdx++)
                        {
                            PlayerTableViewState? curPassView = presenter.LatestView;
                            if (curPassView?.Own?.Decision == null ||
                                !string.Equals(curPassView.Own.Decision.DecisionId, decision.DecisionId, StringComparison.Ordinal))
                            {
                                break;
                            }
                            RaycastAndClick(canvas, passGo);
                            Assert.IsTrue(
                                reconciler.TryBeginAttempt(presenter, curPassView, PlayerActionKind.Pass, null, null, out var passAttempt, out string beginFail),
                                $"Pass begin failed at decision={decision.DecisionId}: {beginFail}");
                            float ackEnd = Time.realtimeSinceStartup + 10f;
                            V3ReconciledActionEvidence? passEv = null;
                            string? passFail = null;
                            while (Time.realtimeSinceStartup < ackEnd)
                            {
                                if (reconciler.TryReconcile(passAttempt!, presenter.LatestView, out passEv, out passFail) &&
                                    presenter.InteractionState.Pending == null)
                                    break;
                                if (!string.IsNullOrEmpty(passFail)) break;
                                yield return null;
                            }
                            if (!string.IsNullOrEmpty(passFail) &&
                                passFail!.StartsWith("RECEIPT_REJECTED:status=Rejected:reason=STALE_STATE_VERSION", StringComparison.Ordinal) &&
                                presenter.LatestView?.Own?.Decision?.DecisionId == decision.DecisionId &&
                                presenter.LatestView.Identity.StateVersion > curPassView.Identity.StateVersion)
                            {
                                yield return null;
                                continue;
                            }
                            Assert.IsTrue(passEv != null && string.IsNullOrEmpty(passFail),
                                $"Pass reconcile failed (step={stepIndex}, dec={decision.DecisionId}): {passFail ?? "TIMEOUT"}");
                            break;
                        }
                        lastConfirmedDecisionId = decision.DecisionId;
                        stepIndex++;
                        yield return null;
                        continue;
                    }

                    Assert.Fail(
                        $"[D-1-01] Unhandled decision with no actionable button/discard: step={stepIndex}, dec={decision.DecisionId}, phase={view.Board.Phase}, actions={decision.Candidates.Count}");
                }

                float settleDeadline = Time.realtimeSinceStartup + 15f;
                while (app.Router.CurrentScene != SceneId.Settlement && Time.realtimeSinceStartup < settleDeadline)
                    yield return null;
                Assert.AreEqual(SceneId.Settlement, app.Router.CurrentScene,
                    $"Real V3 round must complete and enter Settlement. discards={confirmedDiscards}, phase={presenter.LatestView?.Board.Phase}");
                SettlementPresenter? settle = UnityEngine.Object.FindFirstObjectByType<SettlementPresenter>();
                Assert.IsNotNull(settle, "SettlementPresenter must load on entering Settlement scene.");
                SettlementViewModel settledModel = SettlementModelExtractor.Extract(app.Composition.SessionView?.Current);
                Assert.AreEqual(roundId, settledModel.Round?.RoundId,
                    "Settlement RoundId must match the completed table RoundId.");
                Assert.GreaterOrEqual(confirmedDiscards, 2, "At least 2 confirmed V3 discards must be executed.");
                Assert.GreaterOrEqual(confirmedTsumogiri, 1, "At least 1 confirmed tsumogiri discard required.");
                Assert.GreaterOrEqual(confirmedTedashi, 1, "At least 1 confirmed tedashi discard required.");
                CaptureViewportToPng(
                    UnityEngine.Object.FindFirstObjectByType<Canvas>(),
                    1280, 720,
                    Path.Combine(shotDir, "07-lite-v3-settlement.png"));
            }
            finally
            {
                coordinator.ReceiptResolved -= OnReceipt;
                coordinator.Changed -= OnSessionChanged;
            }
        }

        [UnityTest]
        public IEnumerator G2LocalLite_V3Table_MidRoundRiversMultiMeldsAndBannersHaveZeroOverlapAcrossResolutions()
        {
            string root = NewShortRoot("hud");
            string shotDir = GetScreenshotDir();
            LocalLiteRunContext.ResetForTest();
            LocalLiteRunContext.Initialize(Path.Combine(root, "lite-run"), "test", "test", "v3-hud-overlap");
            DestroyExistingAppRoot();

            var app = AppRoot.EnsureInitialized(new AppConfig
            {
                localLiteMode = true,
                localLiteDataRoot = root,
                pumpBarrierTimeoutMs = 5000,
                closeTimeoutMs = 5000,
                cancelObservationMs = 50
            }, null, root);

            ExceptionDispatchInfo? failure = null;
            IEnumerator body = RunMidRoundMultiMeldHudCheckBody(app, shotDir);
            while (true)
            {
                object? current;
                try
                {
                    if (!body.MoveNext()) break;
                    current = body.Current;
                }
                catch (Exception ex)
                {
                    failure = ExceptionDispatchInfo.Capture(ex);
                    break;
                }
                yield return current;
            }

            yield return CleanupApp(app, "V3_HUD_END");
            failure?.Throw();
        }

        private static IEnumerator RunMidRoundMultiMeldHudCheckBody(AppRoot app, string shotDir)
        {
            Task<bool> menuTask = app.Router.LoadAsync(SceneId.Menu);
            yield return WaitTask(menuTask, 30f);
            Assert.IsTrue(menuTask.Result);
            yield return null;
            ClickSceneButton("LocalLiteTestButton");
            yield return null;
            ClickSceneButton("LocalLiteScenario-riichi");

            float deadline = Time.realtimeSinceStartup + 30f;
            while (Time.realtimeSinceStartup < deadline && app.Router.CurrentScene != SceneId.Table)
                yield return null;
            Assert.AreEqual(SceneId.Table, app.Router.CurrentScene);

            TablePresenter? presenter = null;
            deadline = Time.realtimeSinceStartup + 30f;
            while (Time.realtimeSinceStartup < deadline)
            {
                presenter = UnityEngine.Object.FindFirstObjectByType<TablePresenter>();
                if (presenter != null && presenter.LatestView?.Own != null && presenter.LatestView.Board.HasData)
                    break;
                yield return null;
            }
            Assert.IsNotNull(presenter);
            yield return null;
            Canvas.ForceUpdateCanvases();

            V3TableView v3 = presenter!.V3TableView!;
            Assert.IsNotNull(v3);
            Canvas canvas = presenter.GetComponentInParent<Canvas>();

            // Inject active mid-round V3 state with 18+ rivers, riichi, multiple meld groups per seat, and active status/animation banners.
            var midState = new V3TableRenderState
            {
                HasBoardData = true,
                RoundName = "东一局",
                Remaining = 22,
                RiichiSticks = 2,
                Honba = 1,
                DealerSeat = 0,
                CurrentTurnSeat = 0,
                Drawn = 34,
                Selected = 0
            };
            midState.Hand.AddRange(new[] { 0, 1, 2, 3, 4, 5, 6, 7, 8, 9 });
            for (int s = 0; s < 4; s++)
            {
                midState.Public[s].Wind = s;
                midState.Public[s].IsDealer = s == 0;
                midState.Public[s].Score = 25000 - s * 1000;
                midState.Public[s].HasScore = true;
                midState.Public[s].Count = 7;
                midState.Public[s].Riichi = s == 1;
                midState.Public[s].Marker = 9;
                for (int r = 0; r < 18; r++) midState.Public[s].River.Add(r % 34);
                midState.Public[s].Groups.Add(new V3Group(new[] { 27, 27, 27 }, 1));
                midState.Public[s].Groups.Add(new V3Group(new[] { 10, 11, 12 }, 0));
            }
            v3.ApplyState(midState);

            var statusField = typeof(TablePresenter).GetField("_statusBannerText",
                System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic);
            var animField = typeof(TablePresenter).GetField("_animationBannerText",
                System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic);
            var statusBanner = statusField?.GetValue(presenter) as TextMeshProUGUI;
            var animBanner = animField?.GetValue(presenter) as TextMeshProUGUI;
            Assert.IsNotNull(statusBanner);
            Assert.IsNotNull(animBanner);
            statusBanner!.text = "操作已确认执行";
            statusBanner.gameObject.SetActive(true);
            animBanner!.text = "[动画播报] 座位2 碰: 东风";
            animBanner.gameObject.SetActive(true);

            (int W, int H, string File)[] midShots =
            {
                (1280, 720, "08-midround-1280x720.png"),
                (1024, 768, "09-midround-1024x768.png"),
                (2560, 1080, "10-midround-2560x1080.png")
            };
            foreach (var cfg in midShots)
            {
                AssertAndCaptureAspectRatio(canvas, presenter, v3, cfg.W, cfg.H, Path.Combine(shotDir, cfg.File));
            }
        }

        [UnityTest]
        public IEnumerator G2LocalLite_V3Table_19DiscardRiverWithKanAndRiichiButtons_HasZeroOverlapAndClicksCleanly()
        {
            string root = NewShortRoot("kanriver");
            string shotDir = GetScreenshotDir();
            LocalLiteRunContext.ResetForTest();
            LocalLiteRunContext.Initialize(Path.Combine(root, "lite-run"), "test", "test", "v3-kan-river");
            DestroyExistingAppRoot();

            var app = AppRoot.EnsureInitialized(new AppConfig
            {
                localLiteMode = true,
                localLiteDataRoot = root,
                pumpBarrierTimeoutMs = 5000,
                closeTimeoutMs = 5000,
                cancelObservationMs = 50
            }, null, root);

            ExceptionDispatchInfo? failure = null;
            IEnumerator body = Run19DiscardKanRiichiBody(app, shotDir);
            while (true)
            {
                object? current;
                try
                {
                    if (!body.MoveNext()) break;
                    current = body.Current;
                }
                catch (Exception ex)
                {
                    failure = ExceptionDispatchInfo.Capture(ex);
                    break;
                }
                yield return current;
            }

            yield return CleanupApp(app, "V3_KAN_RIVER_END");
            failure?.Throw();
        }

        private static IEnumerator Run19DiscardKanRiichiBody(AppRoot app, string shotDir)
        {
            Task<bool> menuTask = app.Router.LoadAsync(SceneId.Menu);
            yield return WaitTask(menuTask, 30f);
            ClickSceneButton("LocalLiteTestButton");
            yield return null;
            ClickSceneButton("LocalLiteScenario-closed-kan");
            float deadline = Time.realtimeSinceStartup + 30f;
            while (Time.realtimeSinceStartup < deadline && app.Router.CurrentScene != SceneId.Table)
                yield return null;
            Assert.AreEqual(SceneId.Table, app.Router.CurrentScene);

            TablePresenter? presenter = null;
            deadline = Time.realtimeSinceStartup + 30f;
            while (Time.realtimeSinceStartup < deadline)
            {
                presenter = UnityEngine.Object.FindFirstObjectByType<TablePresenter>();
                if (presenter != null && presenter.LatestView?.Own?.Decision != null) break;
                yield return null;
            }
            Assert.IsNotNull(presenter);
            yield return null;
            Canvas.ForceUpdateCanvases();

            V3TableView v3 = presenter!.V3TableView!;
            Canvas canvas = presenter.GetComponentInParent<Canvas>();
            Assert.IsTrue(presenter.IsV3TableActive);

            // Click slot 6 so slot 6 lifts and CancelSelectionButton becomes active alongside KanButton & RiichiButton.
            GameObject slot6Go = v3.GetOwnSlotObject(6)!;
            Assert.IsNotNull(slot6Go);
            RaycastAndClick(canvas, slot6Go);
            yield return null;
            Assert.AreEqual(6, v3.CurrentState!.Selected);

            GameObject? kanGo = GameObject.Find("KanButton");
            GameObject? riichiGo = GameObject.Find("RiichiButton");
            Assert.IsNotNull(kanGo, "Closed-kan scenario must provide active KanButton.");
            Assert.IsTrue(kanGo!.activeInHierarchy);
            if (riichiGo != null)
            {
                riichiGo.SetActive(true);
                typeof(TablePresenter).GetMethod("ReflowV3ActionButtons",
                    System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!.Invoke(presenter, null);
            }

            // Inject 19 bottom discards (entering 4th river row, where old ActionPanel (-198) covered Tile 19/21).
            v3.Graphic!.Model.Public[0].River.Clear();
            for (int r = 0; r < 19; r++) v3.Graphic.Model.Public[0].River.Add(r % 34);
            v3.Graphic.SetVerticesDirty();
            Canvas.ForceUpdateCanvases();

            // Inspect ACTUAL rendered bottom-river face vertices against LIVE screen rects of KanButton, RiichiButton, CancelSelectionButton.
            var cam = Camera.main!;
            var populate = typeof(V3TableGraphic).GetMethod("OnPopulateMesh",
                System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic,
                null, new[] { typeof(VertexHelper) }, null)!;
            foreach (var res in new (int W, int H)[] { (1280, 720), (1024, 768), (2560, 1080) })
            {
                string shotPath = res.W == 1280 ? Path.Combine(shotDir, "11-long-river-actions-1280x720.png") : string.Empty;
                AssertAndCaptureAspectRatio(canvas, presenter, v3, res.W, res.H, shotPath);

                // Extract actual rendered bottom-river face quads from V3TableGraphic.
                var rtTmp = new RenderTexture(res.W, res.H, 24);
                var prevMode = canvas.renderMode;
                var prevCam = canvas.worldCamera;
                var prevTarget = cam.targetTexture;
                try
                {
                    cam.targetTexture = rtTmp;
                    canvas.renderMode = RenderMode.ScreenSpaceCamera;
                    canvas.worldCamera = cam;
                    canvas.planeDistance = 10f;
                    TestScreenshotHelper.ApplyViewport(canvas, res.W, res.H, new Rect(0, 0, res.W, res.H));
                    Canvas.ForceUpdateCanvases();

                    v3.Graphic.RenderOwnHand = false;
                    using var vh = new VertexHelper();
                    populate.Invoke(v3.Graphic, new object[] { vh });
                    var v0 = new UIVertex();
                    var v1 = new UIVertex();
                    var v2 = new UIVertex();
                    var v3v = new UIVertex();
                    var riverScreenRects = new List<Rect>();
                    for (int i = 0; i + 3 < vh.currentVertCount; i += 4)
                    {
                        vh.PopulateUIVertex(ref v0, i);
                        vh.PopulateUIVertex(ref v1, i + 1);
                        vh.PopulateUIVertex(ref v2, i + 2);
                        vh.PopulateUIVertex(ref v3v, i + 3);
                        if (Mathf.Abs(v1.uv0.x - v0.uv0.x) <= 0.001f) continue;
                        // Filter central bottom river quads (table x in [400..680], table y > 320).
                        Vector2[] corners = { v0.position, v1.position, v2.position, v3v.position };
                        float minSX = float.MaxValue, maxSX = float.MinValue, minSY = float.MaxValue, maxSY = float.MinValue;
                        float avgTableX = 0f, avgTableY = 0f;
                        foreach (Vector2 c in corners)
                        {
                            avgTableX += 540f + c.x;
                            avgTableY += 300f - c.y;
                            Vector3 vp = cam.WorldToViewportPoint(v3.Graphic.transform.TransformPoint(c));
                            float sx = vp.x * res.W, sy = vp.y * res.H;
                            if (sx < minSX) minSX = sx;
                            if (sx > maxSX) maxSX = sx;
                            if (sy < minSY) minSY = sy;
                            if (sy > maxSY) maxSY = sy;
                        }
                        avgTableX *= 0.25f;
                        avgTableY *= 0.25f;
                        if (avgTableX >= 400f && avgTableX <= 680f && avgTableY >= 320f)
                        {
                            riverScreenRects.Add(Rect.MinMaxRect(minSX, minSY, maxSX, maxSY));
                        }
                    }
                    Assert.AreEqual(19, riverScreenRects.Count, $"{res.W}x{res.H} must render all 19 bottom river faces.");

                    foreach (string btnName in new[] { "KanButton", "RiichiButton", "CancelSelectionButton" })
                    {
                        GameObject? btnObj = GameObject.Find(btnName);
                        if (btnObj == null || !btnObj.activeInHierarchy) continue;
                        Rect btnRect = GetScreenRect((RectTransform)btnObj.transform, cam, res.W, res.H);
                        for (int idx = 0; idx < riverScreenRects.Count; idx++)
                        {
                            Assert.IsFalse(btnRect.Overlaps(riverScreenRects[idx]),
                                $"{res.W}x{res.H} actual bottom river tile {idx} ({riverScreenRects[idx]}) overlapped by {btnName} ({btnRect}).");
                        }
                    }
                }
                finally
                {
                    v3.Graphic.RenderOwnHand = true;
                    canvas.renderMode = prevMode;
                    canvas.worldCamera = prevCam;
                    cam.targetTexture = prevTarget;
                    UnityEngine.Object.DestroyImmediate(rtTmp);
                    canvas.GetComponentInChildren<SafeAreaFitter>(true)?.ApplySafeArea();
                    Canvas.ForceUpdateCanvases();
                }
            }

            if (riichiGo != null) riichiGo.SetActive(false);
            typeof(TablePresenter).GetMethod("ReflowV3ActionButtons",
                System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!.Invoke(presenter, null);
            yield return null;
            Canvas.ForceUpdateCanvases();

            // Click real KanButton via EventSystem raycast and verify Kan submission triggers KanDraw/Applied.
            RaycastAndClick(canvas, kanGo);
            float waitKan = Time.realtimeSinceStartup + 10f;
            while (Time.realtimeSinceStartup < waitKan &&
                   presenter.LatestView?.Board.Phase != PlayerGamePhase.KanDraw)
            {
                yield return null;
            }
            Assert.AreEqual(PlayerGamePhase.KanDraw, presenter.LatestView?.Board.Phase,
                "Clicking reflowed V3 KanButton via raycast must declare Closed Kan and advance to KanDraw.");
        }

        [UnityTest]
        public IEnumerator G2LocalLite_V3RoundVerification_RejectsDoubleClickWindowMissAndRejectionWithoutFalseCredit()
        {
            string root = NewShortRoot("neg");
            LocalLiteRunContext.ResetForTest();
            LocalLiteRunContext.Initialize(Path.Combine(root, "lite-run"), "test", "test", "v3-neg-credit");
            DestroyExistingAppRoot();

            var app = AppRoot.EnsureInitialized(new AppConfig
            {
                localLiteMode = true,
                localLiteDataRoot = root,
                pumpBarrierTimeoutMs = 5000,
                closeTimeoutMs = 5000,
                cancelObservationMs = 50
            }, null, root);

            ExceptionDispatchInfo? failure = null;
            IEnumerator body = RunNegativeDoubleClickWindowBody(app);
            while (true)
            {
                object? current;
                try
                {
                    if (!body.MoveNext()) break;
                    current = body.Current;
                }
                catch (Exception ex)
                {
                    failure = ExceptionDispatchInfo.Capture(ex);
                    break;
                }
                yield return current;
            }

            yield return CleanupApp(app, "V3_NEG_END");
            failure?.Throw();
        }

        private static IEnumerator RunNegativeDoubleClickWindowBody(AppRoot app)
        {
            Task<bool> menuTask = app.Router.LoadAsync(SceneId.Menu);
            yield return WaitTask(menuTask, 30f);
            ClickSceneButton("LocalLiteTestButton");
            yield return null;
            ClickSceneButton("LocalLiteScenario-riichi");
            float deadline = Time.realtimeSinceStartup + 30f;
            while (Time.realtimeSinceStartup < deadline && app.Router.CurrentScene != SceneId.Table)
                yield return null;

            TablePresenter? presenter = null;
            deadline = Time.realtimeSinceStartup + 30f;
            while (Time.realtimeSinceStartup < deadline)
            {
                presenter = UnityEngine.Object.FindFirstObjectByType<TablePresenter>();
                if (presenter != null && presenter.LatestView?.Own?.Decision != null) break;
                yield return null;
            }
            Assert.IsNotNull(presenter);
            yield return null;
            Canvas.ForceUpdateCanvases();

            V3TableView v3 = presenter!.V3TableView!;
            Canvas canvas = presenter.GetComponentInParent<Canvas>();
            int ownSeat = PlayerTableV3Mapper.ResolveOwnSeat(presenter.LatestView!);
            int initialDiscards = presenter.LatestView!.Seat(ownSeat)!.Discards.Count;
            int slot = FindFirstDiscardableDisplayedIndex(presenter);
            Assert.GreaterOrEqual(slot, 0);
            GameObject slotGo = v3.GetOwnSlotObject(slot)!;

            // 1. Click once -> wait past 0.38s double-click window -> click second time -> must NOT submit or credit discard!
            RaycastAndClick(canvas, slotGo);
            yield return new WaitForSecondsRealtime(0.45f);
            RaycastAndClick(canvas, slotGo);
            yield return null;

            Assert.IsNull(presenter.InteractionState.Pending,
                "Second click outside 0.38s double-click window must not submit a command or count as committed.");
            Assert.AreEqual(initialDiscards, presenter.LatestView.Seat(ownSeat)!.Discards.Count,
                "Expired double-click window must leave visible discards unchanged.");
        }

        private static bool HasDiscardCandidate(PlayerTableViewState view, uint tileId)
        {
            var candidates = view.Own?.Decision?.Candidates;
            if (candidates == null) return false;
            for (int i = 0; i < candidates.Count; i++)
            {
                if (candidates[i].Action == PlayerActionKind.DiscardTile &&
                    candidates[i].TileIds.Count > 0 &&
                    candidates[i].TileIds[0] == tileId)
                    return true;
            }
            return false;
        }

        private static List<uint> GetDisplayedClosedTiles(TablePresenter presenter)
        {
            var field = typeof(TablePresenter).GetField("_displayedClosedTiles",
                System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic);
            return (List<uint>)field!.GetValue(presenter);
        }

        [UnityTest]
        public IEnumerator NonStandaloneEntry_KeepsOriginalTableUiUntouched()
        {
            string root = NewShortRoot("std");
            string shotDir = GetScreenshotDir();
            LocalLiteRunContext.ResetForTest();
            DestroyExistingAppRoot();

            var app = AppRoot.EnsureInitialized(new AppConfig { localLiteMode = false }, null, root);
            ExceptionDispatchInfo? failure = null;
            IEnumerator body = RunNonStandaloneBody(app, shotDir);
            while (true)
            {
                object? current;
                try
                {
                    if (!body.MoveNext()) break;
                    current = body.Current;
                }
                catch (Exception ex)
                {
                    failure = ExceptionDispatchInfo.Capture(ex);
                    break;
                }
                yield return current;
            }

            yield return CleanupApp(app, "V3_PM_STD_END");
            failure?.Throw();
        }

        private static IEnumerator RunNonStandaloneBody(AppRoot app, string shotDir)
        {
            Task<bool> menuTask = app.Router.LoadAsync(SceneId.Menu);
            yield return WaitTask(menuTask, 30f);
            Assert.IsTrue(menuTask.Result);
            yield return null;

            ClickSceneButton("PlayButton");
            float deadline = Time.realtimeSinceStartup + 30f;
            while (Time.realtimeSinceStartup < deadline && app.Router.CurrentScene != SceneId.Lobby)
                yield return null;
            Assert.AreEqual(SceneId.Lobby, app.Router.CurrentScene);

            ClickSceneButton("StartLocalGameButton");
            deadline = Time.realtimeSinceStartup + 30f;
            while (Time.realtimeSinceStartup < deadline && app.Router.CurrentScene != SceneId.Table)
                yield return null;
            Assert.AreEqual(SceneId.Table, app.Router.CurrentScene);

            TablePresenter? presenter = null;
            deadline = Time.realtimeSinceStartup + 30f;
            while (Time.realtimeSinceStartup < deadline)
            {
                presenter = UnityEngine.Object.FindFirstObjectByType<TablePresenter>();
                if (presenter != null && presenter.LatestView?.Board.HasData == true)
                    break;
                yield return null;
            }
            Assert.IsNotNull(presenter);
            yield return null;
            Canvas.ForceUpdateCanvases();

            Assert.IsFalse(LocalLiteRunContext.Enabled);
            Assert.IsFalse(presenter!.IsV3TableActive, "Non-standalone Table must NOT activate V3.");
            Assert.IsNull(presenter.V3TableView, "Non-standalone Table must NOT instantiate V3TableView.");
            Assert.IsNull(presenter.UiModeToggleButton, "Non-standalone Table must NOT add LocalLiteUiToggleButton.");
            Assert.IsTrue(presenter.transform.Find("Seat_0")!.gameObject.activeSelf);
            Assert.IsTrue(presenter.transform.Find("RoundStatusText")!.gameObject.activeSelf);

            Canvas canvas = presenter.GetComponentInParent<Canvas>();
            CaptureViewportToPng(canvas, 1280, 720, Path.Combine(shotDir, "06-non-lite-original.png"));
        }

        private static void AssertAndCaptureAspectRatio(
            Canvas canvas,
            TablePresenter presenter,
            V3TableView v3,
            int width,
            int height,
            string path)
        {
            var cam = Camera.main;
            Assert.IsNotNull(cam);
            var prevMode = canvas.renderMode;
            var prevCamera = canvas.worldCamera;
            var prevTarget = cam!.targetTexture;
            var rt = new RenderTexture(width, height, 24);
            try
            {
                cam.targetTexture = rt;
                canvas.renderMode = RenderMode.ScreenSpaceCamera;
                canvas.worldCamera = cam;
                canvas.planeDistance = 10f;
                TestScreenshotHelper.ApplyViewport(canvas, width, height, new Rect(0, 0, width, height));
                v3.PositionCompassLabels();
                Canvas.ForceUpdateCanvases();
                cam.Render();

                foreach (var label in v3.WindLabels) AssertLabelFits(label, cam, width, height);
                AssertLabelFits(v3.RoundLabel, cam, width, height);
                AssertLabelFits(v3.RemainingLabel, cam, width, height);
                AssertLabelFits(v3.RiichiSticksLabel, cam, width, height);
                AssertLabelFits(v3.HonbaLabel, cam, width, height);

                if (v3.Graphic!.RenderOwnHand && v3.ActiveOwnSlotCount > 0)
                {
                    Transform? cheatTfCheck = presenter.transform.Find("CheatPanel") ?? GameObject.Find("CheatPanel")?.transform;
                    Transform? sortTfCheck = presenter.transform.Find("LocalLiteHandSortButton") ?? GameObject.Find("LocalLiteHandSortButton")?.transform;
                    Rect? cheatRect = cheatTfCheck != null && cheatTfCheck.gameObject.activeInHierarchy
                        ? GetScreenRect((RectTransform)cheatTfCheck, cam, width, height) : (Rect?)null;
                    Rect? sortRect = sortTfCheck != null && sortTfCheck.gameObject.activeInHierarchy
                        ? GetScreenRect((RectTransform)sortTfCheck, cam, width, height) : (Rect?)null;
                    for (int sIdx = 0; sIdx < v3.ActiveOwnSlotCount; sIdx++)
                    {
                        Button? slotBtn = v3.GetOwnSlotButton(sIdx);
                        if (slotBtn == null || !slotBtn.gameObject.activeInHierarchy) continue;
                        Rect slotScreen = GetScreenRect((RectTransform)slotBtn.transform, cam, width, height);
                        if (cheatRect.HasValue)
                            Assert.IsFalse(slotScreen.Overlaps(cheatRect.Value), $"{width}x{height} V3OwnTileSlot_{sIdx} overlaps CheatPanel");
                        if (sortRect.HasValue)
                            Assert.IsFalse(slotScreen.Overlaps(sortRect.Value), $"{width}x{height} V3OwnTileSlot_{sIdx} overlaps LocalLiteHandSortButton");
                        foreach (string actName in new[] { "DiscardButton", "ChiButton", "PonButton", "KanButton", "RiichiButton", "TsumoButton", "RonButton", "PassButton", "CancelSelectionButton" })
                        {
                            Transform? actTf = presenter.transform.Find(actName) ?? GameObject.Find(actName)?.transform;
                            if (actTf != null && actTf.gameObject.activeInHierarchy)
                            {
                                Rect actRect = GetScreenRect((RectTransform)actTf, cam, width, height);
                                Assert.IsFalse(slotScreen.Overlaps(actRect), $"{width}x{height} V3OwnTileSlot_{sIdx} ({slotScreen}) overlaps {actName} ({actRect})");
                            }
                        }
                    }
                }

                // D-01-03: Verify opponent walls & central compass do not overlap controls and buttons hit-test cleanly.
                Rect graphicRect = v3.Graphic!.rectTransform.rect;
                Rect leftWallScreen = ComputeSideWallScreenRect(v3.Graphic.transform, graphicRect, cam, width, height, 1, v3.Graphic.Perspective);
                Rect topWallScreen = ComputeTableAreaScreenRect(v3.Graphic.transform, graphicRect, cam, width, height,
                    new Vector2(360f, 14f), new Vector2(760f, 52f));
                Rect rightWallScreen = ComputeSideWallScreenRect(v3.Graphic.transform, graphicRect, cam, width, height, 3, v3.Graphic.Perspective);
                Rect compassScreen = ComputeTableAreaScreenRect(v3.Graphic.transform, graphicRect, cam, width, height,
                    V3TableGraphic.CompassPoint(-109f, -62f, v3.Graphic.Perspective),
                    V3TableGraphic.CompassPoint(109f, 62f, v3.Graphic.Perspective));

                string[] controlNames =
                {
                    "LocalLiteUiToggleButton", "BackButton", "CheatPanel",
                    "LocalLiteHandSortButton", "SessionInfoText", "DoraIndicatorsText",
                    "TurnCountdownText", "LastDiscardText", "ControlStatusText",
                    "ReleaseControlButton", "ClaimControlButton",
                    "StatusBanner", "AnimationBanner",
                    "DiscardButton", "ChiButton", "PonButton", "KanButton",
                    "RiichiButton", "TsumoButton", "RonButton", "PassButton",
                    "CancelSelectionButton", "DrawnTile"
                };
                // Compute river & meld screen rects per seat to enforce zero HUD overlap on actual rivers and melds.
                Rect topRiverScreen = ComputeRiverSeatScreenRect(v3.Graphic.transform, graphicRect, cam, width, height, 2, v3.Graphic.Perspective);
                Rect leftRiverScreen = ComputeRiverSeatScreenRect(v3.Graphic.transform, graphicRect, cam, width, height, 1, v3.Graphic.Perspective);
                Rect rightRiverScreen = ComputeRiverSeatScreenRect(v3.Graphic.transform, graphicRect, cam, width, height, 3, v3.Graphic.Perspective);
                Rect bottomRiverScreen = ComputeRiverSeatScreenRect(v3.Graphic.transform, graphicRect, cam, width, height, 0, v3.Graphic.Perspective);
                Rect topMeldScreen = ComputeMeldSeatScreenRect(v3.Graphic.transform, graphicRect, cam, width, height, 2, v3.Graphic.Perspective);
                Rect leftMeldScreen = ComputeMeldSeatScreenRect(v3.Graphic.transform, graphicRect, cam, width, height, 1, v3.Graphic.Perspective);
                Rect rightMeldScreen = ComputeMeldSeatScreenRect(v3.Graphic.transform, graphicRect, cam, width, height, 3, v3.Graphic.Perspective);
                Rect bottomMeldScreen = ComputeMeldSeatScreenRect(v3.Graphic.transform, graphicRect, cam, width, height, 0, v3.Graphic.Perspective);

                var regions = new (string Label, Rect Rect)[]
                {
                    ("LeftWall", leftWallScreen),
                    ("TopWall", topWallScreen),
                    ("RightWall", rightWallScreen),
                    ("Compass", compassScreen),
                    ("TopRiver", topRiverScreen),
                    ("LeftRiver", leftRiverScreen),
                    ("RightRiver", rightRiverScreen),
                    ("BottomRiver", bottomRiverScreen),
                    ("TopMeld", topMeldScreen),
                    ("LeftMeld", leftMeldScreen),
                    ("RightMeld", rightMeldScreen),
                    ("BottomMeld", bottomMeldScreen)
                };
                var overlaps = new List<string>();
                foreach (string name in controlNames)
                {
                    Transform? t = presenter.transform.Find(name) ?? GameObject.Find(name)?.transform;
                    if (t == null || !t.gameObject.activeInHierarchy) continue;
                    Rect ctrlScreen = GetScreenRect((RectTransform)t, cam, width, height);
                    foreach (var region in regions)
                    {
                        if (ctrlScreen.Overlaps(region.Rect))
                            overlaps.Add($"{width}x{height} {name} {ctrlScreen} overlaps {region.Label} {region.Rect}");
                    }
                }
                Assert.IsEmpty(overlaps, string.Join("\n", overlaps));

                Transform? cheatTf = presenter.transform.Find("CheatPanel") ?? GameObject.Find("CheatPanel")?.transform;
                if (cheatTf != null && cheatTf.gameObject.activeInHierarchy)
                {
                    Rect cheatScreen = GetScreenRect((RectTransform)cheatTf, cam, width, height);
                    foreach (string handUi in new[] { "CancelSelectionButton", "OwnHandPanel", "DrawnTile", "LocalLiteHandSortButton" })
                    {
                        Transform? hTf = presenter.transform.Find(handUi) ?? GameObject.Find(handUi)?.transform;
                        if (hTf == null || !hTf.gameObject.activeInHierarchy) continue;
                        Rect hScreen = GetScreenRect((RectTransform)hTf, cam, width, height);
                        Assert.IsFalse(cheatScreen.Overlaps(hScreen),
                            $"{width}x{height} CheatPanel {cheatScreen} overlaps {handUi} {hScreen}");
                    }
                }

                if (!string.IsNullOrEmpty(path))
                {
                    RenderTexture.active = rt;
                    var tex = new Texture2D(width, height, TextureFormat.RGB24, false);
                    tex.ReadPixels(new Rect(0, 0, width, height), 0, 0);
                    tex.Apply();
                    File.WriteAllBytes(path, ImageConversion.EncodeToPNG(tex));
                    UnityEngine.Object.DestroyImmediate(tex);
                }
            }
            finally
            {
                RenderTexture.active = null;
                canvas.renderMode = prevMode;
                canvas.worldCamera = prevCamera;
                cam.targetTexture = prevTarget;
                UnityEngine.Object.DestroyImmediate(rt);
                canvas.GetComponentInChildren<SafeAreaFitter>(true)?.ApplySafeArea();
                canvas.GetComponentInChildren<V3TableView>(true)?.PositionCompassLabels();
                Canvas.ForceUpdateCanvases();
            }
        }

        private static void AssertAllV3ButtonsHitTestInLiveCanvas(Canvas canvas)
        {
            UiInputLifecycle.Instance.OnResume();
            UiInputLifecycle.Instance.OnFocusGained();
            Canvas.ForceUpdateCanvases();
            Camera? cam = canvas.renderMode == RenderMode.ScreenSpaceOverlay ? null : canvas.worldCamera;
            string[] hitButtons =
            {
                "LocalLiteUiToggleButton", "BackButton", "LocalLiteHandSortButton",
                "TileMarkButton", "SleeveBloomButton", "BeamSwapButton"
            };
            foreach (string btnName in hitButtons)
            {
                GameObject? go = GameObject.Find(btnName);
                Assert.IsNotNull(go, $"Required button missing in V3 table: {btnName}");
                Assert.IsTrue(go!.activeInHierarchy, $"Required button must be active in V3 table: {btnName}");
                var rtBtn = (RectTransform)go.transform;
                Vector2 pt = RectTransformUtility.WorldToScreenPoint(cam, rtBtn.TransformPoint(rtBtn.rect.center));
                var hits = new List<RaycastResult>();
                EventSystem.current.RaycastAll(new PointerEventData(EventSystem.current) { position = pt }, hits);
                Assert.Greater(hits.Count, 0, $"No live raycast hit for {btnName} at {pt} (screen {Screen.width}x{Screen.height})");
                Assert.IsTrue(hits[0].gameObject == go || hits[0].gameObject.transform.IsChildOf(go.transform),
                    $"Expected live raycast hit on {btnName}, got {hits[0].gameObject.name}");
            }
        }

        private static Rect ComputeRiverSeatScreenRect(Transform graphicTransform, Rect graphicLocalRect, Camera cam, int width, int height, int seat, bool perspective)
        {
            bool side = seat == 1 || seat == 3;
            float yBase = side ? 77f : seat == 2 ? 69f : 55f;
            float yFar = yBase + (seat == 0 ? 5 : 3) * 26f;
            return ComputeTableAreaScreenRect(graphicTransform, graphicLocalRect, cam, width, height,
                V3TableGraphic.Project(seat, -54f, yBase, 0f, true, perspective),
                V3TableGraphic.Project(seat, 54f, yBase, 0f, true, perspective),
                V3TableGraphic.Project(seat, -54f, yFar, 5.2f, true, perspective),
                V3TableGraphic.Project(seat, 54f, yFar, 5.2f, true, perspective));
        }

        private static Rect ComputeMeldSeatScreenRect(Transform graphicTransform, Rect graphicLocalRect, Camera cam, int width, int height, int seat, bool perspective)
        {
            return ComputeTableAreaScreenRect(graphicTransform, graphicLocalRect, cam, width, height,
                V3TableGraphic.Project(seat, -214f, -44f, 0f, false, perspective),
                V3TableGraphic.Project(seat, 0f, -44f, 0f, false, perspective),
                V3TableGraphic.Project(seat, -214f, 0f, 15f, false, perspective),
                V3TableGraphic.Project(seat, 0f, 0f, 15f, false, perspective));
        }

        private static void AssertV3ContinuousStandingTwoToneCaps(V3TableGraphic graphic)
        {
            var populate = typeof(V3TableGraphic).GetMethod(
                "OnPopulateMesh",
                System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance,
                null, new[] { typeof(VertexHelper) }, null)!;
            using var vh = new VertexHelper();
            populate.Invoke(graphic, new object[] { vh });

            bool foundYellowBack = false;
            bool foundWhiteFront = false;
            var va = new UIVertex();
            var vc = new UIVertex();
            for (int i = 0; i + 3 < vh.currentVertCount; i += 4)
            {
                vh.PopulateUIVertex(ref va, i);
                vh.PopulateUIVertex(ref vc, i + 2);
                if (va.position.y > -180f) continue;
                Color c = va.color;
                if (c.r > 0.75f && c.g > 0.45f && c.g < c.r - 0.12f && c.b < 0.35f)
                    foundYellowBack = true;
                if (c.r > 0.88f && c.g > 0.88f && c.b > 0.85f && va.uv0.x == V3FaceSheet.White.x)
                    foundWhiteFront = true;
            }
            Assert.IsTrue(foundYellowBack, "Production V3 standing own hand/drawn cap must have yellow back edge.");
            Assert.IsTrue(foundWhiteFront, "Production V3 standing own hand/drawn cap must have white player-facing edge.");
        }

        private static Vector2 TableToScreenPoint(Canvas canvas, V3TableGraphic graphic, Vector2 tablePoint)
        {
            Camera? cam = canvas.renderMode == RenderMode.ScreenSpaceOverlay ? null : canvas.worldCamera;
            Rect r = graphic.rectTransform.rect;
            Vector2 local = new Vector2(
                r.xMin + tablePoint.x * r.width / V3TableGraphic.TableDesignWidth,
                r.yMax - tablePoint.y * r.height / V3TableGraphic.TableDesignHeight);
            return RectTransformUtility.WorldToScreenPoint(cam, graphic.rectTransform.TransformPoint(local));
        }

        private static void AssertLivePolygonOutlineHitAndMiss(Canvas canvas, V3TableView v3, TablePresenter presenter)
        {
            UiInputLifecycle.Instance.OnResume();
            UiInputLifecycle.Instance.OnFocusGained();
            Canvas.ForceUpdateCanvases();
            V3TableGraphic graphic = v3.Graphic!;

            // 1. Slanted blank upper-left corner outside tile 0 outline must NOT hit V3OwnTileSlot_0.
            Assert.IsTrue(graphic.TryGetOwnTileTableRect(0, out Rect r0));
            Vector2 blankCornerPt = TableToScreenPoint(canvas, graphic, new Vector2(r0.xMin + 0.15f, r0.yMin + 1.5f));
            var hits = new List<RaycastResult>();
            EventSystem.current.RaycastAll(new PointerEventData(EventSystem.current) { position = blankCornerPt }, hits);
            bool hitAnySlot = hits.Exists(h => h.gameObject.name.StartsWith("V3OwnTileSlot_", StringComparison.Ordinal));
            Assert.IsFalse(hitAnySlot, "Upper-left blank corner outside first cap slant must not hit any V3 slot in EventSystem.");

            // 2. 12-unit gap between last closed tile and drawn tile must NOT hit any slot.
            int handCount = graphic.Model.Hand.Count;
            Assert.IsTrue(graphic.TryGetOwnTileTableRect(handCount - 1, out Rect rLastClosed));
            Assert.IsTrue(graphic.TryGetOwnTileTableRect(handCount, out Rect rDrawn));
            Vector2 gapPt = TableToScreenPoint(canvas, graphic, new Vector2((rLastClosed.xMax + rDrawn.xMin) * 0.5f, rDrawn.center.y));
            hits.Clear();
            EventSystem.current.RaycastAll(new PointerEventData(EventSystem.current) { position = gapPt }, hits);
            hitAnySlot = hits.Exists(h => h.gameObject.name.StartsWith("V3OwnTileSlot_", StringComparison.Ordinal));
            Assert.IsFalse(hitAnySlot, "12-unit gap between closed hand and drawn tile must not hit any V3 slot in EventSystem.");
        }

        private static void AssertLiftedTileOutlineHitAndVacatedMiss(Canvas canvas, V3TableView v3, int liftedSlot)
        {
            Canvas.ForceUpdateCanvases();
            V3TableGraphic graphic = v3.Graphic!;
            Assert.IsTrue(graphic.TryGetOwnTileTableRect(liftedSlot, out Rect liftedRect));
            Vector2 vacatedBelowPt = TableToScreenPoint(canvas, graphic, new Vector2(liftedRect.center.x, liftedRect.yMax + 8f));
            var hits = new List<RaycastResult>();
            EventSystem.current.RaycastAll(new PointerEventData(EventSystem.current) { position = vacatedBelowPt }, hits);
            bool hitLifted = hits.Exists(h => h.gameObject == v3.GetOwnSlotObject(liftedSlot));
            Assert.IsFalse(hitLifted, "Empty area beneath lifted selected tile must not hit the lifted slot.");
        }

        private static void RaycastSlantedDrawnCapAndClick(Canvas canvas, V3TableView v3)
        {
            UiInputLifecycle.Instance.OnResume();
            UiInputLifecycle.Instance.OnFocusGained();
            Canvas.ForceUpdateCanvases();
            V3TableGraphic graphic = v3.Graphic!;
            int handCount = graphic.Model.Hand.Count;
            Assert.IsTrue(V3TableGraphic.TryComputeOwnTileOutline(
                handCount, handCount, true, graphic.Model.Selected,
                out Vector2 dTopLeft, out _, out _, out Vector2 dFaceLeft, out _, out _));
            Vector2 capTablePt = V3TableGraphic.MapPoint(0, Vector2.Lerp(dTopLeft, dFaceLeft, 0.25f) + new Vector2(0.15f, 0f), graphic.Model.Skin);
            Vector2 capScreenPt = TableToScreenPoint(canvas, graphic, capTablePt);
            var ped = new PointerEventData(EventSystem.current)
            {
                position = capScreenPt,
                pointerId = -1,
                button = PointerEventData.InputButton.Left,
                eligibleForClick = true
            };
            var hits = new List<RaycastResult>();
            EventSystem.current.RaycastAll(ped, hits);
            GameObject drawnGo = v3.GetOwnSlotObject(handCount)!;
            Assert.Greater(hits.Count, 0);
            Assert.AreEqual(drawnGo, hits[0].gameObject, $"Slanted left cap at {capScreenPt} must hit drawn slot.");
            ExecuteEvents.Execute(drawnGo, ped, ExecuteEvents.pointerDownHandler);
            ExecuteEvents.Execute(drawnGo, ped, ExecuteEvents.pointerUpHandler);
            ExecuteEvents.Execute(drawnGo, ped, ExecuteEvents.pointerClickHandler);
        }

        private static Rect GetScreenRect(RectTransform rt, Camera cam, int width, int height)
        {
            var corners = new Vector3[4];
            rt.GetWorldCorners(corners);
            float minX = float.MaxValue, minY = float.MaxValue, maxX = float.MinValue, maxY = float.MinValue;
            for (int i = 0; i < 4; i++)
            {
                Vector3 vp = cam.WorldToViewportPoint(corners[i]);
                float sx = vp.x * width;
                float sy = vp.y * height;
                if (sx < minX) minX = sx;
                if (sx > maxX) maxX = sx;
                if (sy < minY) minY = sy;
                if (sy > maxY) maxY = sy;
            }
            return Rect.MinMaxRect(minX, minY, maxX, maxY);
        }

        private static Rect ComputeSideWallScreenRect(Transform graphicTransform, Rect graphicLocalRect, Camera cam, int width, int height, int seat, bool perspective)
        {
            return ComputeTableAreaScreenRect(graphicTransform, graphicLocalRect, cam, width, height,
                V3TableGraphic.SidePoint(seat, 0f, -10.5f, 0f, perspective),
                V3TableGraphic.SidePoint(seat, 0f, 4.3f, 0f, perspective),
                V3TableGraphic.SidePoint(seat, 0f, -10.5f, 13.5f, perspective),
                V3TableGraphic.SidePoint(seat, 0f, 4.3f, 13.5f, perspective),
                V3TableGraphic.SidePoint(seat, 14f, -10.5f, 0f, perspective),
                V3TableGraphic.SidePoint(seat, 14f, 4.3f, 0f, perspective),
                V3TableGraphic.SidePoint(seat, 14f, -10.5f, 13.5f, perspective),
                V3TableGraphic.SidePoint(seat, 14f, 4.3f, 13.5f, perspective));
        }

        private static Rect ComputeTableAreaScreenRect(Transform graphicTransform, Rect graphicLocalRect, Camera cam, int width, int height, params Vector2[] tablePoints)
        {
            float minX = float.MaxValue, minY = float.MaxValue, maxX = float.MinValue, maxY = float.MinValue;
            foreach (Vector2 p in tablePoints)
            {
                Vector3 local = new Vector3(
                    graphicLocalRect.xMin + p.x * graphicLocalRect.width / 1080f,
                    graphicLocalRect.yMax - p.y * graphicLocalRect.height / 600f,
                    0f);
                Vector3 world = graphicTransform.TransformPoint(local);
                Vector3 vp = cam.WorldToViewportPoint(world);
                float sx = vp.x * width;
                float sy = vp.y * height;
                if (sx < minX) minX = sx;
                if (sx > maxX) maxX = sx;
                if (sy < minY) minY = sy;
                if (sy > maxY) maxY = sy;
            }
            return Rect.MinMaxRect(minX, minY, maxX, maxY);
        }

        private static IEnumerator CleanupApp(AppRoot app, string reason)
        {
            try
            {
                if (app.Router.CurrentScene == SceneId.Table)
                {
                    Task<bool> back = app.Router.ReturnToMenuAsync();
                    yield return WaitTask(back, 20f);
                    Assert.IsTrue(back.Result, $"{reason}: ReturnToMenuAsync must succeed cleanly.");
                }

                Task<ShutdownResult> shutdown = app.Composition.ShutdownAsync(reason);
                yield return WaitTask(shutdown, 20f);
                Assert.AreEqual(ShutdownOutcome.Completed, shutdown.Result.Outcome,
                    $"{reason}: AppComposition.ShutdownAsync must complete cleanly.");
                Assert.IsNull(app.Composition.SessionCoordinator,
                    $"{reason}: SessionCoordinator must be released.");
                if (app.Composition.ChannelFactory is LocalTableChannelFactory localFactory)
                {
                    Assert.IsFalse(localFactory.IsRoomOpen,
                        $"{reason}: Owned local room must be closed after teardown.");
                }
            }
            finally
            {
                LocalLiteRunContext.ResetForTest();
                DestroyExistingAppRoot();
            }
        }

        private static void CaptureViewportToPng(Canvas canvas, int width, int height, string path)
        {
            var cam = Camera.main;
            Assert.IsNotNull(cam);
            var prevMode = canvas.renderMode;
            var prevCamera = canvas.worldCamera;
            var prevTarget = cam!.targetTexture;
            var rt = new RenderTexture(width, height, 24);
            try
            {
                cam.targetTexture = rt;
                canvas.renderMode = RenderMode.ScreenSpaceCamera;
                canvas.worldCamera = cam;
                canvas.planeDistance = 10f;
                TestScreenshotHelper.ApplyViewport(canvas, width, height, new Rect(0, 0, width, height));
                Canvas.ForceUpdateCanvases();
                cam.Render();

                if (!string.IsNullOrEmpty(path))
                {
                    RenderTexture.active = rt;
                    var tex = new Texture2D(width, height, TextureFormat.RGB24, false);
                    tex.ReadPixels(new Rect(0, 0, width, height), 0, 0);
                    tex.Apply();
                    File.WriteAllBytes(path, ImageConversion.EncodeToPNG(tex));
                    UnityEngine.Object.DestroyImmediate(tex);
                }
            }
            finally
            {
                RenderTexture.active = null;
                canvas.renderMode = prevMode;
                canvas.worldCamera = prevCamera;
                cam.targetTexture = prevTarget;
                UnityEngine.Object.DestroyImmediate(rt);
                canvas.GetComponentInChildren<SafeAreaFitter>(true)?.ApplySafeArea();
                canvas.GetComponentInChildren<V3TableView>(true)?.PositionCompassLabels();
                Canvas.ForceUpdateCanvases();
            }
        }

        private static void AssertLabelFits(TMP_Text? label, Camera cam, int width, int height)
        {
            Assert.IsNotNull(label);
            if (string.IsNullOrEmpty(label!.text)) return;
            label.ForceMeshUpdate();
            Assert.LessOrEqual(label.preferredHeight, label.rectTransform.rect.height + 1f,
                $"{width}x{height} {label.name} height overflow");
            var corners = new Vector3[4];
            label.rectTransform.GetWorldCorners(corners);
            for (int i = 0; i < 4; i++)
            {
                Vector3 vp = cam.WorldToViewportPoint(corners[i]);
                Assert.That(vp.x * width, Is.InRange(-1f, width + 1f), $"{width}x{height} {label.name} x out of bounds");
                Assert.That(vp.y * height, Is.InRange(-1f, height + 1f), $"{width}x{height} {label.name} y out of bounds");
            }
        }

        private static int FindFirstDiscardableDisplayedIndex(TablePresenter presenter)
        {
            var view = presenter.LatestView;
            if (view?.Own?.Decision == null) return -1;
            var displayedField = typeof(TablePresenter).GetField("_displayedClosedTiles",
                System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic);
            var displayed = displayedField?.GetValue(presenter) as List<uint>;
            if (displayed == null) return -1;

            var discardable = new HashSet<uint>();
            foreach (var c in view.Own.Decision.Candidates)
            {
                if (c.Action == PlayerActionKind.DiscardTile && c.TileIds.Count > 0)
                    discardable.Add(c.TileIds[0]);
            }
            for (int i = 0; i < displayed.Count && i < 14; i++)
            {
                if (discardable.Contains(displayed[i])) return i;
            }
            return -1;
        }

        private static bool HasAction(PlayerDecisionState? decision, PlayerActionKind kind)
        {
            if (decision == null) return false;
            for (int i = 0; i < decision.Candidates.Count; i++)
                if (decision.Candidates[i].Action == kind) return true;
            return false;
        }

        private static void ClickSceneButton(string name)
        {
            Button? button = GameObject.Find(name)?.GetComponent<Button>();
            Assert.IsNotNull(button, "Scene button not found: " + name);
            UiInputLifecycle.Instance.NotifySubmit(button!.gameObject);
            button.onClick.Invoke();
        }

        private static void RaycastAndClick(Canvas canvas, GameObject target)
        {
            UiInputLifecycle.Instance.OnResume();
            UiInputLifecycle.Instance.OnFocusGained();
            Canvas.ForceUpdateCanvases();
            var rt = (RectTransform)target.transform;
            var camera = canvas.renderMode == RenderMode.ScreenSpaceOverlay ? null : canvas.worldCamera;
            Vector2 screenPos = RectTransformUtility.WorldToScreenPoint(camera, rt.TransformPoint(rt.rect.center));
            var ped = new PointerEventData(EventSystem.current)
            {
                position = screenPos,
                pointerId = -1,
                button = PointerEventData.InputButton.Left,
                eligibleForClick = true
            };
            var results = new List<RaycastResult>();
            EventSystem.current.RaycastAll(ped, results);
            Assert.Greater(results.Count, 0, $"Raycast found no target for {target.name} at {screenPos} (screen {Screen.width}x{Screen.height})");
            GameObject hit = results[0].gameObject;
            Assert.IsTrue(hit == target || hit.transform.IsChildOf(target.transform),
                $"Expected raycast hit on {target.name}, got {hit.name}");
            ExecuteEvents.Execute(target, ped, ExecuteEvents.pointerDownHandler);
            ExecuteEvents.Execute(target, ped, ExecuteEvents.pointerUpHandler);
            ExecuteEvents.Execute(target, ped, ExecuteEvents.pointerClickHandler);
        }

        private static IEnumerator WaitTask(Task task, float timeoutSeconds)
        {
            float deadline = Time.realtimeSinceStartup + timeoutSeconds;
            while (!task.IsCompleted && Time.realtimeSinceStartup < deadline) yield return null;
            Assert.IsTrue(task.IsCompleted, "Task timed out.");
            if (task.IsFaulted) throw task.Exception!;
        }

        private static void DestroyExistingAppRoot()
        {
            AppRoot? previous = UnityEngine.Object.FindFirstObjectByType<AppRoot>();
            if (previous != null) UnityEngine.Object.DestroyImmediate(previous.gameObject);
        }

        [UnityTest]
        public IEnumerator G2LocalLite_Phase3_Actions_MultiCandidates_Riichi_AndMultiDoraSweep_WorkWithoutOverlapOrLeak()
        {
            string root = NewShortRoot("p3actions");
            string shotDir = GetScreenshotDir();
            LocalLiteRunContext.ResetForTest();
            LocalLiteRunContext.Initialize(Path.Combine(root, "lite-run"), "test", "test", "v3-phase3-actions");
            DestroyExistingAppRoot();

            var app = AppRoot.EnsureInitialized(new AppConfig
            {
                localLiteMode = true,
                localLiteDataRoot = root,
                pumpBarrierTimeoutMs = 5000,
                closeTimeoutMs = 5000,
                cancelObservationMs = 50
            }, null, root);

            ExceptionDispatchInfo? failure = null;
            IEnumerator body = RunPhase3ActionsAndDoraBody(app, shotDir);
            while (true)
            {
                object? current;
                try
                {
                    if (!body.MoveNext()) break;
                    current = body.Current;
                }
                catch (Exception ex)
                {
                    failure = ExceptionDispatchInfo.Capture(ex);
                    break;
                }
                yield return current;
            }

            yield return CleanupApp(app, "V3_PHASE3_ACTIONS_END");
            failure?.Throw();
        }

        private static IEnumerator RunPhase3ActionsAndDoraBody(AppRoot app, string shotDir)
        {
            Task<bool> menuTask = app.Router.LoadAsync(SceneId.Menu);
            yield return WaitTask(menuTask, 30f);
            Assert.IsTrue(menuTask.Result);
            ClickSceneButton("LocalLiteTestButton");
            yield return null;
            ClickSceneButton("LocalLiteScenario-closed-kan");

            float deadline = Time.realtimeSinceStartup + 30f;
            while (Time.realtimeSinceStartup < deadline && app.Router.CurrentScene != SceneId.Table)
                yield return null;
            Assert.AreEqual(SceneId.Table, app.Router.CurrentScene);

            TablePresenter? presenter = null;
            deadline = Time.realtimeSinceStartup + 30f;
            while (Time.realtimeSinceStartup < deadline)
            {
                presenter = UnityEngine.Object.FindFirstObjectByType<TablePresenter>();
                if (presenter != null && presenter.LatestView?.Own?.Decision != null && presenter.LatestView.Board.HasData)
                    break;
                yield return null;
            }
            Assert.IsNotNull(presenter);
            V3TableView v3 = presenter!.V3TableView!;
            Assert.IsNotNull(v3);
            V3TableGraphic graphic = v3.Graphic!;
            Assert.IsNotNull(graphic);
            Canvas canvas = presenter.GetComponentInParent<Canvas>();
            Assert.IsNotNull(canvas);

            yield return null;
            Canvas.ForceUpdateCanvases();

            // 1. Verify 5-slot Dora rack in top-left open pocket and single-material shader setup.
            Assert.AreEqual(5, graphic.LastDoraSlotCount, "Dora rack must render 5 slots.");
            Assert.IsTrue(graphic.HasSweepMaterial, "V3TableTile shader material must load cleanly.");
            var doraTextField = typeof(TablePresenter).GetField("_doraIndicatorsText",
                System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic);
            var doraText = doraTextField?.GetValue(presenter) as TextMeshProUGUI;
            if (doraText != null)
            {
                Assert.IsFalse(doraText.gameObject.activeSelf, "Redundant DoraIndicatorsText must be hidden in V3.");
            }

            // 2. Verify sweep at off phase (0.8f) vs active phase (0.25f) across own hand, open meld, closed kan middle, and river without stacking.
            var sweepModel = new V3TableRenderState
            {
                HasBoardData = true,
                RoundName = "东一局",
                Remaining = 42,
                RiichiSticks = 1,
                Honba = 0,
                DealerSeat = 0,
                CurrentTurnSeat = 0,
                Drawn = 34 // red5m (19) -> also dora! Must emit 1 sweep quad only.
            };
            // Indicators: 3 (4m->5m/red5m), 3 (duplicate 4m!), 108->111? No, V3 face 30 (N->E=27)
            sweepModel.DoraIndicators.AddRange(new[] { 3, 3, 30 });
            sweepModel.Hand.AddRange(new[] { 0, 4, 34, 13, 35, 27, 28, 31, 32, 33 });
            sweepModel.Public[0].Score = 25000;
            sweepModel.Public[0].HasScore = true;
            sweepModel.Public[0].River.AddRange(new[] { 4, 34, 13, 27 }); // 3 shiny
            sweepModel.Public[0].Groups.Add(new V3Group(new[] { -1, 34, 4, -1 }, -1)); // 2 middle shiny
            sweepModel.Public[1].Count = 7;
            sweepModel.Public[1].Score = 25000;
            sweepModel.Public[1].HasScore = true;
            sweepModel.Public[1].Groups.Add(new V3Group(new[] { 27, 27, 27 }, 1)); // 3 shiny
            sweepModel.Public[2].Count = 10;
            sweepModel.Public[2].Score = 25000;
            sweepModel.Public[2].HasScore = true;
            sweepModel.Public[2].Groups.Add(new V3Group(new[] { -1, -1, -1, -1 }, -1)); // 0 shiny
            sweepModel.Public[3].Count = 13;
            sweepModel.Public[3].Score = 25000;
            sweepModel.Public[3].HasScore = true;
            v3.ApplyState(sweepModel);
            Canvas.ForceUpdateCanvases();

            graphic.SetSweepManualPhase(0.80f);
            CaptureViewportToPng(canvas, 1280, 720, Path.Combine(shotDir, "phase3-01-sweep-off.png"));
            graphic.SetSweepManualPhase(0.24f);
            CaptureViewportToPng(canvas, 1280, 720, Path.Combine(shotDir, "phase3-02-sweep-mid.png"));
            graphic.SetSweepManualPhase(0.36f);
            CaptureViewportToPng(canvas, 1280, 720, Path.Combine(shotDir, "phase3-02b-sweep-late.png"));
            graphic.SetSweepManualPhase(null);
            // 4 (hand) + 1 (drawn) + 3 (river0) + 2 (own closedkan) + 3 (seat1 pon) = 13 exact quads
            Assert.AreEqual(13, graphic.LastSweepQuadCount, "PlayMode sweep mesh count must remain single-layer without stacking.");

            // 3. Re-sync real snapshot, test multi-candidate Chi & Kan cards, red-five distinction, click-through blocking, and Cancel vs Pass.
            var sessionField = typeof(TablePresenter).GetField("_sessionView",
                System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!;
            var sessionView = (ISessionView)sessionField.GetValue(presenter)!;

            // Restore live view then open candidate panel cleanly using a synthetic multi-candidate decision frame with same binding
            PlayerTableViewState liveView = presenter.LatestView!;
            var binding = sessionView.Current.Binding!;
            var multiSnap = new Mahjong.Contracts.Wire.PlayerSnapshot
            {
                SessionId = liveView.Identity.SessionId,
                RoundId = liveView.Identity.RoundId,
                StateVersion = liveView.Identity.StateVersion + 1,
                EventSeq = liveView.Identity.StateVersion + 1,
                Cursor = new Mahjong.Contracts.Wire.StreamCursor
                {
                    StreamVersion = liveView.Identity.StateVersion + 1,
                    ProjectionSeq = liveView.Identity.StateVersion + 1
                },
                PublicView = sessionView.Current.PlayerSnapshot!.PublicView.Clone(),
                PrivateView = sessionView.Current.PlayerSnapshot!.PrivateView.Clone()
            };
            multiSnap.PrivateView.Decision = new Mahjong.Contracts.Wire.DecisionView
            {
                DecisionId = "pm-multi-dec",
                ControlEpoch = liveView.Own!.Control!.ControlEpoch,
                DeadlineRemainingMs = 20000
            };
            var aChi1 = new Mahjong.Contracts.Wire.LegalActionView { ActionType = 5, OptionId = "chi-norm" };
            aChi1.TileIds.AddRange(new uint[] { 12, 16, 20 }); // 4m 5m 6m
            var aChi2 = new Mahjong.Contracts.Wire.LegalActionView { ActionType = 5, OptionId = "chi-red5" };
            aChi2.TileIds.AddRange(new uint[] { 12, 16, 19 }); // 4m 赤5m 6m
            var aKan1 = new Mahjong.Contracts.Wire.LegalActionView { ActionType = 7, OptionId = "closed-kan-m1" };
            aKan1.TileIds.AddRange(new uint[] { 0, 1, 2, 3 });
            var aKan2 = new Mahjong.Contracts.Wire.LegalActionView { ActionType = 7, OptionId = "added-kan-p5" };
            aKan2.TileIds.AddRange(new uint[] { 88, 89, 90, 91 });
            var aPass = new Mahjong.Contracts.Wire.LegalActionView { ActionType = 11, OptionId = "pass" };
            multiSnap.PrivateView.Decision.Actions.Add(aChi1);
            multiSnap.PrivateView.Decision.Actions.Add(aChi2);
            multiSnap.PrivateView.Decision.Actions.Add(aKan1);
            multiSnap.PrivateView.Decision.Actions.Add(aKan2);
            multiSnap.PrivateView.Decision.Actions.Add(aPass);

            var multiState = new SessionViewState(
                sessionView.Current.Generation,
                TableConnectionState.Ready,
                new TableSessionBinding(
                    new SessionId(binding.SessionId), new RoomId(binding.RoomId), binding.TableId,
                    (ProtocolRole)binding.Role, binding.SeatId,
                    new ConnectionEpoch(binding.ConnectionEpoch), new OwnerEpoch(binding.OwnerEpoch),
                    new BindingEpoch(binding.BindingEpoch),
                    new RequestScope(new RequestScopeId(binding.ScopeId), binding.AccountId, (ProtocolRole)binding.Role, new RoomId(binding.RoomId), 1000, 2000),
                    new StreamBaseline(new StateVersion(multiSnap.StateVersion), new EventSeq(multiSnap.EventSeq),
                        new StreamCursor(new StreamVersion(multiSnap.Cursor.StreamVersion), new ProjectionSeq(multiSnap.Cursor.ProjectionSeq)))),
                multiSnap, null, null, null, null);

            presenter.OnSessionViewChanged(presenter, multiState);
            yield return null;
            Canvas.ForceUpdateCanvases();

            var chiBtn = GameObject.Find("ChiButton")?.GetComponent<Button>();
            var kanBtn = GameObject.Find("KanButton")?.GetComponent<Button>();
            var actionRoot = GameObject.Find("ActionPanel");
            Assert.IsNotNull(chiBtn);
            Assert.IsTrue(chiBtn!.gameObject.activeInHierarchy);
            RaycastAndClick(canvas, chiBtn.gameObject);
            yield return null;
            Canvas.ForceUpdateCanvases();

            var candPanel = GameObject.Find("CandidateSelectionPanel");
            Assert.IsNotNull(candPanel);
            Assert.IsTrue(candPanel!.activeInHierarchy, "Multi-candidate Chi must open CandidateSelectionPanel.");
            Assert.IsFalse(actionRoot!.activeInHierarchy, "ActionPanel must hide while CandidateSelectionPanel is open in V3.");

            // Check real tile sprites & Red5 badge on option 1 vs option 0
            var cand0 = GameObject.Find("CandidateOption_0")!;
            var cand1 = GameObject.Find("CandidateOption_1")!;
            Assert.IsTrue(cand0.transform.Find("V3CandidateTilesRow/V3CandidateTile_2/Face")!.GetComponent<Image>().sprite != null);
            Assert.IsTrue(cand1.transform.Find("V3CandidateTilesRow/V3CandidateTile_2/V3RedFiveMark")!.gameObject.activeSelf,
                "Red5 tile 19 must show V3RedFiveMark badge.");

            // Click-through check: raycasting over V3OwnTileSlot_0 while candidate panel is open must hit V3CandidateInputBlocker
            var slot0 = v3.GetOwnSlotObject(0)!;
            var blocker = GameObject.Find("V3CandidateInputBlocker")!;
            var blockerPed = new PointerEventData(EventSystem.current)
            {
                position = RectTransformUtility.WorldToScreenPoint(
                    canvas.renderMode == RenderMode.ScreenSpaceOverlay ? null : canvas.worldCamera,
                    ((RectTransform)slot0.transform).TransformPoint(((RectTransform)slot0.transform).rect.center)),
                pointerId = -1
            };
            var blockerHits = new List<RaycastResult>();
            EventSystem.current.RaycastAll(blockerPed, blockerHits);
            Assert.Greater(blockerHits.Count, 0);
            Assert.AreEqual(blocker, blockerHits[0].gameObject, "Backdrop blocker must intercept clicks outside candidate cards.");

            // Assert candidate cards stay outside center compass/river pockets at 1280x720 and 2560x1080
            CaptureViewportToPng(canvas, 1280, 720, Path.Combine(shotDir, "phase3-03-candidates-chi.png"));
            Assert.IsFalse(presenter.InteractionState.Selection.HasSelection &&
                           presenter.InteractionState.Selection.Action?.Action == PlayerActionKind.Pass,
                "Opening candidates must not select Pass.");

            var cancelCandBtn = GameObject.Find("CancelCandidateOptionButton")!.GetComponent<Button>();
            RaycastAndClick(canvas, cancelCandBtn.gameObject);
            yield return null;
            Assert.IsFalse(candPanel.activeInHierarchy);
            Assert.IsTrue(actionRoot.activeInHierarchy);

            // Multi-candidate Kan screenshot & explicit option check
            RaycastAndClick(canvas, kanBtn!.gameObject);
            yield return null;
            Canvas.ForceUpdateCanvases();
            CaptureViewportToPng(canvas, 1280, 720, Path.Combine(shotDir, "phase3-04-candidates-kan.png"));
            RaycastAndClick(canvas, cancelCandBtn.gameObject);
            yield return null;

            // PlayMode Riichi declaration mode: enter Riichi mode, verify Cancel returns to normal without submitting Pass
            var riichiSnap = multiSnap.Clone();
            riichiSnap.StateVersion += 1;
            riichiSnap.EventSeq += 1;
            riichiSnap.Cursor.StreamVersion = riichiSnap.StateVersion;
            riichiSnap.Cursor.ProjectionSeq = riichiSnap.StateVersion;
            riichiSnap.PrivateView.Decision = new Mahjong.Contracts.Wire.DecisionView
            {
                DecisionId = "pm-riichi-dec",
                ControlEpoch = liveView.Own!.Control!.ControlEpoch,
                DeadlineRemainingMs = 20000
            };
            uint firstClosed = riichiSnap.PrivateView.ClosedTiles[0];
            uint secondClosed = riichiSnap.PrivateView.ClosedTiles[1];
            var rDisp0 = new Mahjong.Contracts.Wire.LegalActionView { ActionType = 4, OptionId = "d0" };
            rDisp0.TileIds.Add(firstClosed);
            var rDisp1 = new Mahjong.Contracts.Wire.LegalActionView { ActionType = 4, OptionId = "d1" };
            rDisp1.TileIds.Add(secondClosed);
            var rAct = new Mahjong.Contracts.Wire.LegalActionView { ActionType = 8, OptionId = "riichi-" + firstClosed };
            rAct.TileIds.Add(firstClosed);
            var rPass = new Mahjong.Contracts.Wire.LegalActionView { ActionType = 11, OptionId = "pass" };
            riichiSnap.PrivateView.Decision.Actions.Add(rDisp0);
            riichiSnap.PrivateView.Decision.Actions.Add(rDisp1);
            riichiSnap.PrivateView.Decision.Actions.Add(rAct);
            riichiSnap.PrivateView.Decision.Actions.Add(rPass);

            var riichiState = new SessionViewState(
                sessionView.Current.Generation,
                TableConnectionState.Ready,
                new TableSessionBinding(
                    new SessionId(binding.SessionId), new RoomId(binding.RoomId), binding.TableId,
                    (ProtocolRole)binding.Role, binding.SeatId,
                    new ConnectionEpoch(binding.ConnectionEpoch), new OwnerEpoch(binding.OwnerEpoch),
                    new BindingEpoch(binding.BindingEpoch),
                    new RequestScope(new RequestScopeId(binding.ScopeId), binding.AccountId, (ProtocolRole)binding.Role, new RoomId(binding.RoomId), 1000, 2000),
                    new StreamBaseline(new StateVersion(riichiSnap.StateVersion), new EventSeq(riichiSnap.EventSeq),
                        new StreamCursor(new StreamVersion(riichiSnap.Cursor.StreamVersion), new ProjectionSeq(riichiSnap.Cursor.ProjectionSeq)))),
                riichiSnap, null, null, null, null);

            presenter.OnSessionViewChanged(presenter, riichiState);
            yield return null;
            Canvas.ForceUpdateCanvases();

            var riichiBtn = actionRoot.transform.Find("RiichiButton")!.GetComponent<Button>();
            var passBtn = actionRoot.transform.Find("PassButton")!.GetComponent<Button>();
            var cancelSelBtn = actionRoot.transform.Find("CancelSelectionButton")!.GetComponent<Button>();
            var confirmBtn = actionRoot.transform.Find("DiscardButton")!.GetComponent<Button>();
            Assert.IsTrue(riichiBtn.gameObject.activeInHierarchy);
            RaycastAndClick(canvas, riichiBtn.gameObject);
            yield return null;
            Canvas.ForceUpdateCanvases();

            Assert.IsFalse(passBtn.gameObject.activeInHierarchy, "Pass must hide during V3 Riichi declaration mode.");
            Assert.IsTrue(cancelSelBtn.gameObject.activeInHierarchy);
            RaycastAndClick(canvas, slot0);
            yield return null;
            Assert.IsTrue(confirmBtn.gameObject.activeInHierarchy, "Confirm Riichi must activate after picking legal declaration tile.");
            CaptureViewportToPng(canvas, 1280, 720, Path.Combine(shotDir, "phase3-04b-riichi-mode.png"));
            RaycastAndClick(canvas, cancelSelBtn.gameObject);
            yield return null;
            Assert.IsTrue(passBtn.gameObject.activeInHierarchy, "CancelSelection must exit Riichi mode cleanly without Pass.");

            // 4. Legacy toggle & back
            ClickSceneButton("LocalLiteUiToggleButton");
            yield return null;
            Assert.IsFalse(presenter.IsV3TableActive);
            if (doraText != null) Assert.IsTrue(doraText.gameObject.activeSelf);
            ClickSceneButton("LocalLiteUiToggleButton");
            yield return null;
            Assert.IsTrue(presenter.IsV3TableActive);
        }

        [UnityTest]
        public IEnumerator G2LocalLite_Phase3_MultiRound_MatchToSettlement_AutoOpensOnce_ContinuesAndReturnsToMenu()
        {
            string root = NewShortRoot("p3match");
            string shotDir = GetScreenshotDir();
            LocalLiteRunContext.ResetForTest();
            LocalLiteRunContext.Initialize(Path.Combine(root, "lite-run"), "test", "test", "v3-phase3-match");
            DestroyExistingAppRoot();

            var app = AppRoot.EnsureInitialized(new AppConfig
            {
                localLiteMode = true,
                localLiteDataRoot = root,
                pumpBarrierTimeoutMs = 5000,
                closeTimeoutMs = 5000,
                cancelObservationMs = 50
            }, null, root);
            if (app.Composition.ChannelFactory is LocalTableChannelFactory localFactory)
            {
                localFactory.LiteDeterministicSeedForTest = 20261217;
            }

            ExceptionDispatchInfo? failure = null;
            IEnumerator body = RunPhase3MultiRoundBody(app, shotDir);
            while (true)
            {
                object? current;
                try
                {
                    if (!body.MoveNext()) break;
                    current = body.Current;
                }
                catch (Exception ex)
                {
                    failure = ExceptionDispatchInfo.Capture(ex);
                    break;
                }
                yield return current;
            }

            yield return CleanupApp(app, "V3_PHASE3_MATCH_END");
            failure?.Throw();
        }

        private static IEnumerator RunPhase3MultiRoundBody(AppRoot app, string shotDir)
        {
            Task<bool> menuTask = app.Router.LoadAsync(SceneId.Menu);
            yield return WaitTask(menuTask, 30f);
            Assert.IsTrue(menuTask.Result);
            yield return null;

            // Select Tonpuusen (East only) when Menu starts on Hanchan so MatchEnd is reachable concisely.
            var lengthField = typeof(MenuPresenter).GetField("_selectedMatchLength",
                System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic);
            var menuPresenter = UnityEngine.Object.FindFirstObjectByType<MenuPresenter>();
            if (menuPresenter != null && lengthField != null &&
                (MatchLength)lengthField.GetValue(menuPresenter) == MatchLength.Hanchan)
            {
                ClickSceneButton("LocalLiteMatchLengthButton");
                yield return null;
            }

            // Standard product entry: PlayButton -> Confirm Opening Choice -> V3 Table
            ClickSceneButton("PlayButton");
            yield return null;
            float deadline = Time.realtimeSinceStartup + 15f;
            while (Time.realtimeSinceStartup < deadline && GameObject.Find("OpeningChoiceConfirm") == null)
                yield return null;
            ClickSceneButton("OpeningChoiceConfirm");

            int roundsCompleted = 0;
            string? firstRoundId = null;
            bool verifiedReentryGuard = false;
            bool finishedMatch = false;

            while (roundsCompleted < 4 && !finishedMatch)
            {
                deadline = Time.realtimeSinceStartup + 30f;
                while (Time.realtimeSinceStartup < deadline && app.Router.CurrentScene != SceneId.Table)
                    yield return null;
                Assert.AreEqual(SceneId.Table, app.Router.CurrentScene, $"Round {roundsCompleted + 1} did not reach Table scene.");

                TablePresenter? presenter = null;
                deadline = Time.realtimeSinceStartup + 30f;
                while (Time.realtimeSinceStartup < deadline)
                {
                    presenter = UnityEngine.Object.FindFirstObjectByType<TablePresenter>();
                    if (presenter != null && presenter.LatestView?.Own != null && presenter.LatestView.Board.HasData)
                        break;
                    yield return null;
                }
                Assert.IsNotNull(presenter);
                string thisRoundId = presenter!.LatestView!.Identity.RoundId;
                Assert.IsFalse(string.IsNullOrEmpty(thisRoundId));
                if (firstRoundId == null)
                {
                    firstRoundId = thisRoundId;
                }
                else
                {
                    Assert.AreNotEqual(firstRoundId, thisRoundId, "Next round must transition to a fresh RoundId.");
                    Assert.IsFalse(presenter.InteractionState.Selection.HasSelection, "Next round must start with clear selection.");
                }

                // Play real human decisions in this round until Settlement scene opens automatically
                SessionCoordinator? sessionCoord = app.Composition.SessionCoordinator;
                Assert.IsNotNull(sessionCoord, $"Round {roundsCompleted + 1} SessionCoordinator missing.");
                var multiMapper = new PlayerTableProjectionMapper(new SystemTableClientClock());
                var multiReconciler = new V3RoundActionReconciler();
                void OnMultiReceipt(object? sender, TableReceiptResolvedEventArgs e) => multiReconciler.RecordReceipt(e);
                void OnMultiChanged(object? sender, SessionViewState s)
                {
                    PlayerTableViewState? proj = s.PlayerSnapshot != null ? multiMapper.Project(s) : null;
                    multiReconciler.RecordPublication(s, proj);
                }
                sessionCoord!.ReceiptResolved += OnMultiReceipt;
                sessionCoord.Changed += OnMultiChanged;
                if (sessionCoord.Current != null) OnMultiChanged(app, sessionCoord.Current);

                int roundReconciledCount = 0;
                try
                {
                    string? lastAttemptDecisionId = null;
                    float roundDeadline = Time.realtimeSinceStartup + 90f;
                    while (Time.realtimeSinceStartup < roundDeadline && app.Router.CurrentScene == SceneId.Table)
                    {
                        var view = presenter.LatestView;
                        if (view != null && (view.Board.Phase == PlayerGamePhase.RoundEnd || view.Board.Phase == PlayerGamePhase.MatchEnd))
                            break;

                        var dec = view?.Own?.Decision;
                        if (dec == null ||
                            string.Equals(dec.DecisionId, lastAttemptDecisionId, StringComparison.Ordinal) ||
                            presenter.InteractionState.Pending != null)
                        {
                            yield return null;
                            continue;
                        }

                        if (view!.Own!.Control != null && view.Own.Control.ControlledByComputer)
                        {
                            yield return null;
                            continue;
                        }

                        yield return null;
                        Canvas.ForceUpdateCanvases();
                        view = presenter.LatestView;
                        dec = view?.Own?.Decision;
                        if (dec == null ||
                            string.Equals(dec.DecisionId, lastAttemptDecisionId, StringComparison.Ordinal) ||
                            presenter.InteractionState.Pending != null)
                        {
                            continue;
                        }

                        UiInputLifecycle.Instance.OnResume();
                        UiInputLifecycle.Instance.OnFocusGained();

                        if (HasAction(dec, PlayerActionKind.DeclareTsumo) &&
                            GameObject.Find("TsumoButton") is { activeInHierarchy: true })
                        {
                            ClickSceneButton("TsumoButton");
                            Assert.IsTrue(multiReconciler.TryBeginAttempt(presenter, view, PlayerActionKind.DeclareTsumo, null, null, out var att, out var fail), fail);
                            float w = Time.realtimeSinceStartup + 10f;
                            V3ReconciledActionEvidence? ev = null;
                            string? rFail = null;
                            while (Time.realtimeSinceStartup < w)
                            {
                                if (multiReconciler.TryReconcile(att!, presenter.LatestView, out ev, out rFail) && presenter.InteractionState.Pending == null) break;
                                if (!string.IsNullOrEmpty(rFail)) break;
                                yield return null;
                            }
                            Assert.IsNull(rFail, rFail);
                            Assert.IsNotNull(ev, $"Round {roundsCompleted + 1} Tsumo not reconciled.");
                            lastAttemptDecisionId = dec.DecisionId;
                            roundReconciledCount++;
                        }
                        else if (HasAction(dec, PlayerActionKind.DeclareRon) &&
                                 GameObject.Find("RonButton") is { activeInHierarchy: true })
                        {
                            ClickSceneButton("RonButton");
                            Assert.IsTrue(multiReconciler.TryBeginAttempt(presenter, view, PlayerActionKind.DeclareRon, null, null, out var att, out var fail), fail);
                            float w = Time.realtimeSinceStartup + 10f;
                            V3ReconciledActionEvidence? ev = null;
                            string? rFail = null;
                            while (Time.realtimeSinceStartup < w)
                            {
                                if (multiReconciler.TryReconcile(att!, presenter.LatestView, out ev, out rFail) && presenter.InteractionState.Pending == null) break;
                                if (!string.IsNullOrEmpty(rFail)) break;
                                yield return null;
                            }
                            Assert.IsNull(rFail, rFail);
                            Assert.IsNotNull(ev, $"Round {roundsCompleted + 1} Ron not reconciled.");
                            lastAttemptDecisionId = dec.DecisionId;
                            roundReconciledCount++;
                        }
                        else if (HasAction(dec, PlayerActionKind.DrawTile) &&
                                 GameObject.Find("DiscardButton") is { activeInHierarchy: true })
                        {
                            ClickSceneButton("DiscardButton");
                            Assert.IsTrue(multiReconciler.TryBeginAttempt(presenter, view, PlayerActionKind.DrawTile, null, null, out var att, out var fail), fail);
                            float w = Time.realtimeSinceStartup + 10f;
                            V3ReconciledActionEvidence? ev = null;
                            string? rFail = null;
                            while (Time.realtimeSinceStartup < w)
                            {
                                if (multiReconciler.TryReconcile(att!, presenter.LatestView, out ev, out rFail) && presenter.InteractionState.Pending == null) break;
                                if (!string.IsNullOrEmpty(rFail)) break;
                                yield return null;
                            }
                            Assert.IsNull(rFail, rFail);
                            Assert.IsNotNull(ev, $"Round {roundsCompleted + 1} DrawTile not reconciled.");
                            lastAttemptDecisionId = dec.DecisionId;
                            roundReconciledCount++;
                        }
                        else if (HasAction(dec, PlayerActionKind.DiscardTile))
                        {
                            int idx = FindFirstDiscardableV3SlotOrDisplayed(presenter);
                            if (idx >= 0)
                            {
                                int totalDiscardsBefore = 0;
                                for (int si = 0; si < view.Seats.Count; si++)
                                    totalDiscardsBefore += view.Seats[si].Discards.Count + view.Seats[si].Melds.Count;
                                uint expectedTile = 0;
                                bool expectedTsumogiri = false;
                                if (idx == view.Own.ClosedTiles.Count && view.Own.DrawnTileId.HasValue)
                                {
                                    expectedTile = view.Own.DrawnTileId.Value;
                                    expectedTsumogiri = totalDiscardsBefore > 0;
                                }
                                else
                                {
                                    var displayedField = typeof(TablePresenter).GetField("_displayedClosedTiles",
                                        System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic);
                                    var displayed = displayedField?.GetValue(presenter) as List<uint>;
                                    if (displayed != null && idx < displayed.Count)
                                        expectedTile = displayed[idx];
                                }

                                var v3 = presenter.V3TableView!;
                                ClickV3SlotForTest(v3, idx);
                                yield return null;
                                ClickV3SlotForTest(v3, idx);
                                Assert.IsTrue(multiReconciler.TryBeginAttempt(presenter, view, PlayerActionKind.DiscardTile, expectedTile, expectedTsumogiri, out var att, out var fail), fail);
                                float w = Time.realtimeSinceStartup + 10f;
                                V3ReconciledActionEvidence? ev = null;
                                string? rFail = null;
                                while (Time.realtimeSinceStartup < w)
                                {
                                    if (multiReconciler.TryReconcile(att!, presenter.LatestView, out ev, out rFail) && presenter.InteractionState.Pending == null) break;
                                    if (!string.IsNullOrEmpty(rFail)) break;
                                    yield return null;
                                }
                                Assert.IsNull(rFail, rFail);
                                Assert.IsNotNull(ev, $"Round {roundsCompleted + 1} DiscardTile not reconciled.");
                                lastAttemptDecisionId = dec.DecisionId;
                                roundReconciledCount++;
                            }
                        }
                        else if (HasAction(dec, PlayerActionKind.Pass) &&
                                 GameObject.Find("PassButton") is { activeInHierarchy: true })
                        {
                            ClickSceneButton("PassButton");
                            Assert.IsTrue(multiReconciler.TryBeginAttempt(presenter, view, PlayerActionKind.Pass, null, null, out var att, out var fail), fail);
                            float w = Time.realtimeSinceStartup + 10f;
                            V3ReconciledActionEvidence? ev = null;
                            string? rFail = null;
                            while (Time.realtimeSinceStartup < w)
                            {
                                if (multiReconciler.TryReconcile(att!, presenter.LatestView, out ev, out rFail) && presenter.InteractionState.Pending == null) break;
                                if (!string.IsNullOrEmpty(rFail)) break;
                                yield return null;
                            }
                            if (!string.IsNullOrEmpty(rFail) &&
                                rFail!.StartsWith("RECEIPT_REJECTED:status=Rejected:reason=STALE_STATE_VERSION", StringComparison.Ordinal) &&
                                presenter.LatestView?.Own?.Decision?.DecisionId == dec.DecisionId &&
                                presenter.LatestView.Identity.StateVersion > view.Identity.StateVersion)
                            {
                                // Sibling AI responded in same ResponseWindow and bumped StateVersion; do not credit rejected click, re-submit cleanly on updated view.
                                yield return null;
                                continue;
                            }
                            Assert.IsNull(rFail, rFail);
                            Assert.IsNotNull(ev, $"Round {roundsCompleted + 1} Pass not reconciled.");
                            lastAttemptDecisionId = dec.DecisionId;
                            roundReconciledCount++;
                        }
                        yield return null;
                    }
                }
                finally
                {
                    sessionCoord.ReceiptResolved -= OnMultiReceipt;
                    sessionCoord.Changed -= OnMultiChanged;
                }

                Assert.GreaterOrEqual(roundReconciledCount, 1, $"Round {roundsCompleted + 1} ({thisRoundId}) must record at least one reconciled human action.");

                // Wait for Settlement scene load
                deadline = Time.realtimeSinceStartup + 20f;
                while (Time.realtimeSinceStartup < deadline && app.Router.CurrentScene != SceneId.Settlement)
                    yield return null;
                Assert.AreEqual(SceneId.Settlement, app.Router.CurrentScene,
                    $"Round {roundsCompleted + 1} ({thisRoundId}) failed to open Settlement. phase={presenter.LatestView?.Board.Phase} dec={presenter.LatestView?.Own?.Decision?.DecisionId} pending={presenter.InteractionState.Pending != null} accepting={UiInputLifecycle.Instance.AcceptingInput}");

                SettlementPresenter? settlement = null;
                deadline = Time.realtimeSinceStartup + 15f;
                while (Time.realtimeSinceStartup < deadline)
                {
                    settlement = UnityEngine.Object.FindFirstObjectByType<SettlementPresenter>();
                    if (settlement != null && !string.IsNullOrEmpty(settlement.RoundInfoText?.text))
                        break;
                    yield return null;
                }
                Assert.IsNotNull(settlement);
                StringAssert.Contains(thisRoundId, settlement!.RoundInfoText?.text,
                    $"Settlement must display corresponding RoundId {thisRoundId}.");
                StringAssert.DoesNotContain("尚未到达", settlement.PaymentsText?.text,
                    "Completed round settlement must show authoritative payments/deltas.");
                StringAssert.Contains("席位0:", settlement.NewScoresText?.text,
                    "Completed round settlement must display authoritative 4-seat NewScores.");
                roundsCompleted++;

                if (!verifiedReentryGuard)
                {
                    verifiedReentryGuard = true;
                    Assert.IsFalse(app.Router.TryOpenLocalMatchSettlement(thisRoundId),
                        "TryOpenLocalMatchSettlement must refuse reopening the same roundId.");
                }

                yield return null;
                Canvas.ForceUpdateCanvases();
                Canvas setCanvas = settlement!.GetComponentInParent<Canvas>();
                CaptureViewportToPng(setCanvas, 1280, 720,
                    Path.Combine(shotDir, $"phase3-settlement-r{roundsCompleted}.png"));

                LocalLiteMatchProgress? progress = app.Router.CurrentMatchProgress;
                Assert.IsNotNull(progress);
                finishedMatch = progress!.Finished;

                if (finishedMatch || roundsCompleted >= 4)
                {
                    if (finishedMatch)
                    {
                        StringAssert.Contains("整场", settlement.TitleText?.text);
                        var restartGo = GameObject.Find("LocalLiteRestartButton");
                        Assert.IsTrue(restartGo == null || !restartGo.activeInHierarchy,
                            "MatchEnd must hide continue-round button.");
                    }
                    ClickSceneButton("BackButton");
                    deadline = Time.realtimeSinceStartup + 20f;
                    while (Time.realtimeSinceStartup < deadline && app.Router.CurrentScene != SceneId.Menu)
                        yield return null;
                    Assert.AreEqual(SceneId.Menu, app.Router.CurrentScene, "BackButton at Settlement must return to Menu.");
                    break;
                }

                ClickSceneButton("LocalLiteRestartButton");
                yield return null;
                deadline = Time.realtimeSinceStartup + 15f;
                while (Time.realtimeSinceStartup < deadline && GameObject.Find("OpeningChoiceConfirm") == null)
                    yield return null;
                ClickSceneButton("OpeningChoiceConfirm");
            }

            Assert.GreaterOrEqual(roundsCompleted, 2, "Tonpuusen match must complete at least 2 consecutive rounds cleanly.");
        }

        [UnityTest]
        public IEnumerator G2LocalLite_V3Table_28ChiCandidates_PaginationRedFiveEntityIdsAndResolutions()
        {
            string root = NewShortRoot("p3chi28");
            LocalLiteRunContext.ResetForTest();
            LocalLiteRunContext.Initialize(Path.Combine(root, "lite-run"), "test", "test", "v3-chi-28");
            DestroyExistingAppRoot();

            var app = AppRoot.EnsureInitialized(new AppConfig
            {
                localLiteMode = true,
                localLiteDataRoot = root,
                pumpBarrierTimeoutMs = 5000,
                closeTimeoutMs = 5000,
                cancelObservationMs = 50
            }, null, root);

            ExceptionDispatchInfo? failure = null;
            IEnumerator body = Run28ChiCandidateBody(app);
            while (true)
            {
                object? current;
                try
                {
                    if (!body.MoveNext()) break;
                    current = body.Current;
                }
                catch (Exception ex)
                {
                    failure = ExceptionDispatchInfo.Capture(ex);
                    break;
                }
                yield return current;
            }

            yield return CleanupApp(app, "V3_CHI_28_END");
            failure?.Throw();
        }

        private static IEnumerator Run28ChiCandidateBody(AppRoot app)
        {
            Task<bool> tableTask = app.Router.LoadAsync(SceneId.Table);
            yield return WaitTask(tableTask, 30f);
            Assert.IsTrue(tableTask.Result);
            yield return null;

            TablePresenter presenter = UnityEngine.Object.FindFirstObjectByType<TablePresenter>();
            Assert.IsNotNull(presenter);
            Canvas canvas = presenter.GetComponentInParent<Canvas>();
            Assert.IsNotNull(canvas);

            var sink = new RecordingCommandSink();
            var coordinator = new TestCoordinatorView();
            presenter.ConfigureLocalLitePresentation(true);
            presenter.Bind(sink, app.Router, coordinator);
            presenter.SetUseV3Table(true);
            yield return null;

            // D-1-02 exact repro: target 17 against hand 8,9,10,11,12,13,14,15,16,20,21,24,25 (28 Chi combinations) + red5 test
            var hand = new uint[] { 8, 9, 10, 11, 12, 13, 14, 15, 16, 20, 21, 24, 25 };
            var combinations = new List<(uint a, uint b)>();
            for (int i = 0; i < hand.Length; i++)
            {
                for (int j = i + 1; j < hand.Length; j++)
                {
                    var kinds = new[] { (int)(hand[i] / 4), (int)(hand[j] / 4), 17 / 4 };
                    Array.Sort(kinds);
                    if (kinds[1] == kinds[0] + 1 && kinds[2] == kinds[1] + 1 && kinds[2] < 9)
                        combinations.Add((hand[i], hand[j]));
                }
            }
            Assert.GreaterOrEqual(combinations.Count, 28);

            var priv = new Mahjong.Contracts.Wire.PlayerPrivateView
            {
                Seat = 0,
                Control = new Mahjong.Contracts.Wire.PlayerControlView { ControlEpoch = 1, ControlVersion = 1 },
                Decision = new Mahjong.Contracts.Wire.DecisionView { DecisionId = "dec-chi28", ControlEpoch = 1, DeadlineRemainingMs = 20000 }
            };
            priv.ClosedTiles.AddRange(hand);
            for (int i = 0; i < combinations.Count; i++)
            {
                var lv = new Mahjong.Contracts.Wire.LegalActionView
                {
                    ActionType = (uint)ProtocolActionType.DeclareChi,
                    OptionId = $"chi28-{i}"
                };
                lv.TileIds.Add(combinations[i].a);
                lv.TileIds.Add(combinations[i].b);
                lv.TileIds.Add(17u);
                priv.Decision.Actions.Add(lv);
            }
            priv.Decision.Actions.Add(new Mahjong.Contracts.Wire.LegalActionView
            {
                ActionType = (uint)ProtocolActionType.Pass,
                OptionId = "pass28"
            });

            var pub = new Mahjong.Contracts.Wire.PublicMatchView
            {
                Board = new Mahjong.Contracts.Wire.PublicBoardView
                {
                    Phase = Mahjong.Contracts.Wire.GamePhase.ResponseWindow,
                    RoundWind = 1,
                    RoundNumber = 1,
                    WallRemaining = 50,
                    CurrentSeat = 3
                },
                Session = new Mahjong.Contracts.Wire.PublicSessionSummary()
            };
            pub.Board.DoraIndicators.Add(108u);
            for (int s = 0; s < 4; s++)
            {
                pub.Board.Scores.Add(new Mahjong.Contracts.Wire.ScoreView { Seat = s, Score = 25000 });
                pub.Board.Players.Add(new Mahjong.Contracts.Wire.PlayerPublicView { Seat = s, HandCount = 13u });
            }
            var snap = new Mahjong.Contracts.Wire.PlayerSnapshot
            {
                SessionId = "s28",
                RoundId = "r28",
                StateVersion = 1,
                EventSeq = 1,
                Cursor = new Mahjong.Contracts.Wire.StreamCursor { StreamVersion = 1, ProjectionSeq = 1 },
                PublicView = pub,
                PrivateView = priv
            };
            var binding = new TableSessionBinding(
                new SessionId("s28"), new RoomId("room28"), "t28", ProtocolRole.Player, 0,
                new ConnectionEpoch(1), new OwnerEpoch(1), new BindingEpoch(1),
                new RequestScope(new RequestScopeId("sc28"), "p0", ProtocolRole.Player, new RoomId("room28"), 1000, 2000),
                new StreamBaseline(new StateVersion(1), new EventSeq(1),
                    new StreamCursor(new StreamVersion(1), new ProjectionSeq(1))));
            coordinator.Publish(new SessionViewState(1, TableConnectionState.Ready, binding, snap, null, null, null, null, isFullBaseline: true));
            yield return null;
            Canvas.ForceUpdateCanvases();

            var chiBtn = GameObject.Find("ChiButton");
            Assert.IsNotNull(chiBtn);
            RaycastAndClick(canvas, chiBtn);
            yield return null;
            Canvas.ForceUpdateCanvases();

            // Check multi-resolution screen bounds, mutual non-overlap, and pagination raycast hit across 1024x768, 1280x720, 2560x1080
            var resolutions = new (int w, int h)[]
            {
                (1024, 768),
                (1280, 720),
                (2560, 1080)
            };
            var nextBtnGo = GameObject.Find("V3CandidateNextPageButton");
            var prevBtnGo = GameObject.Find("V3CandidatePrevPageButton");
            var cancelGo = GameObject.Find("CancelCandidateOptionButton");
            Assert.IsNotNull(nextBtnGo);
            Assert.IsNotNull(prevBtnGo);
            Assert.IsNotNull(cancelGo);

            var btnsField = typeof(TablePresenter).GetField("_candidateOptionButtons",
                System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic);
            Camera? cam = Camera.main;
            Assert.IsNotNull(cam);
            var prevMode = canvas.renderMode;
            var prevCamera = canvas.worldCamera;
            var prevTarget = cam!.targetTexture;
            var scaler = canvas.GetComponent<CanvasScaler>();
            var prevScaleMode = scaler != null ? scaler.uiScaleMode : CanvasScaler.ScaleMode.ScaleWithScreenSize;
            float prevScaleFactor = scaler != null ? scaler.scaleFactor : 1f;

            foreach (var res in resolutions)
            {
                var rt = new RenderTexture(res.w, res.h, 24);
                try
                {
                    cam.targetTexture = rt;
                    canvas.renderMode = RenderMode.ScreenSpaceCamera;
                    canvas.worldCamera = cam;
                    canvas.planeDistance = 10f;
                    TestScreenshotHelper.ApplyViewport(canvas, res.w, res.h, new Rect(0, 0, res.w, res.h));
                    Canvas.ForceUpdateCanvases();
                    cam.Render();

                    var poolNow = (Button[])btnsField!.GetValue(presenter);
                    var rects = new List<Rect>();
                    for (int i = 0; i < poolNow.Length; i++)
                    {
                        if (poolNow[i] != null && poolNow[i].gameObject.activeInHierarchy)
                            rects.Add(GetScreenRect((RectTransform)poolNow[i].transform, cam, res.w, res.h));
                    }
                    if (prevBtnGo!.activeInHierarchy) rects.Add(GetScreenRect((RectTransform)prevBtnGo.transform, cam, res.w, res.h));
                    if (nextBtnGo!.activeInHierarchy) rects.Add(GetScreenRect((RectTransform)nextBtnGo.transform, cam, res.w, res.h));
                    rects.Add(GetScreenRect((RectTransform)cancelGo!.transform, cam, res.w, res.h));

                    for (int a = 0; a < rects.Count; a++)
                    {
                        Assert.IsTrue(
                            rects[a].xMin >= -1f && rects[a].xMax <= res.w + 1f &&
                            rects[a].yMin >= -1f && rects[a].yMax <= res.h + 1f,
                            $"Candidate card {a} out of {res.w}x{res.h}: {rects[a]}");
                        for (int b = a + 1; b < rects.Count; b++)
                        {
                            Assert.IsFalse(rects[a].Overlaps(rects[b]),
                                $"Overlap at {res.w}x{res.h}: {rects[a]} vs {rects[b]}");
                        }
                    }

                    // Test real raycast hits while rendered in this viewport!
                    RaycastAndClick(canvas, nextBtnGo!);
                    yield return null;
                    Canvas.ForceUpdateCanvases();
                    cam.Render();
                    RaycastAndClick(canvas, prevBtnGo!);
                    yield return null;
                }
                finally
                {
                    cam.targetTexture = prevTarget;
                    canvas.renderMode = prevMode;
                    canvas.worldCamera = prevCamera;
                    if (scaler != null)
                    {
                        scaler.uiScaleMode = prevScaleMode;
                        scaler.scaleFactor = prevScaleFactor;
                    }
                    UnityEngine.Object.DestroyImmediate(rt);
                    canvas.GetComponentInChildren<SafeAreaFitter>(true)?.ApplySafeArea();
                    canvas.GetComponentInChildren<V3TableView>(true)?.PositionCompassLabels();
                    Canvas.ForceUpdateCanvases();
                }
                yield return null;
            }

            // Cancel must not submit Pass
            RaycastAndClick(canvas, cancelGo!);
            yield return null;
            Assert.AreEqual(0, sink.Submitted.Count, "Cancel must never send Pass.");

            // Re-open, page to last page and raycast-click the final (28th) option
            RaycastAndClick(canvas, chiBtn);
            yield return null;
            for (int p = 0; p < 5; p++)
            {
                RaycastAndClick(canvas, nextBtnGo!);
                yield return null;
            }
            var pool = (Button[])btnsField!.GetValue(presenter);
            GameObject? lastSlotGo = null;
            for (int i = 0; i < pool.Length; i++)
            {
                if (pool[i] != null && pool[i].gameObject.activeInHierarchy) lastSlotGo = pool[i].gameObject;
            }
            Assert.IsNotNull(lastSlotGo);
            RaycastAndClick(canvas, lastSlotGo!);
            yield return null;
            Assert.AreEqual(1, sink.Submitted.Count);
            var expectedLast = CommandPayloadFactory.SubmitAction(
                "r28", "dec-chi28", 1, ProtocolActionType.DeclareChi, $"chi28-{combinations.Count - 1}",
                new[] { combinations[combinations.Count - 1].a, combinations[combinations.Count - 1].b, 17u });
            Assert.IsTrue(expectedLast.Equals(sink.Submitted[0].Payload),
                "Final paginated option raycast click must submit exact optionId.");
        }

        [UnityTest]
        public IEnumerator G2LocalLite_V3Table_SettlementRonTsumoDraw_DisplaysAuthoritativeScoresAndDistinguishesMissingVsZero()
        {
            string root = NewShortRoot("p3settle");
            LocalLiteRunContext.ResetForTest();
            LocalLiteRunContext.Initialize(Path.Combine(root, "lite-run"), "test", "test", "v3-settle-kinds");
            DestroyExistingAppRoot();

            var app = AppRoot.EnsureInitialized(new AppConfig
            {
                localLiteMode = true,
                localLiteDataRoot = root,
                pumpBarrierTimeoutMs = 5000,
                closeTimeoutMs = 5000,
                cancelObservationMs = 50
            }, null, root);

            ExceptionDispatchInfo? failure = null;
            IEnumerator body = RunSettlementRonTsumoDrawBody(app);
            while (true)
            {
                object? current;
                try
                {
                    if (!body.MoveNext()) break;
                    current = body.Current;
                }
                catch (Exception ex)
                {
                    failure = ExceptionDispatchInfo.Capture(ex);
                    break;
                }
                yield return current;
            }

            yield return CleanupApp(app, "V3_SETTLEMENT_KINDS_END");
            failure?.Throw();
        }

        private static IEnumerator RunSettlementRonTsumoDrawBody(AppRoot app)
        {
            Task<bool> settleTask = app.Router.LoadAsync(SceneId.Settlement);
            yield return WaitTask(settleTask, 30f);
            Assert.IsTrue(settleTask.Result);
            yield return null;

            SettlementPresenter presenter = UnityEngine.Object.FindFirstObjectByType<SettlementPresenter>();
            Assert.IsNotNull(presenter);
            var nav = new RecordingSettlementSummaryNav();
            presenter.Initialize(nav);

            var binding = new TableSessionBinding(
                new SessionId("s-sk"), new RoomId("room-sk"), "t-sk", ProtocolRole.Player, 0,
                new ConnectionEpoch(1), new OwnerEpoch(1), new BindingEpoch(1),
                new RequestScope(new RequestScopeId("sc-sk"), "p0", ProtocolRole.Player, new RoomId("room-sk"), 1000, 2000),
                new StreamBaseline(new StateVersion(1), new EventSeq(1),
                    new StreamCursor(new StreamVersion(1), new ProjectionSeq(1))));

            // 1. Tsumo with authorized Ura Dora
            var tsumoSnap = new Mahjong.Contracts.Wire.PublicSnapshot
            {
                SessionId = "s-sk",
                RoundId = "r-tsumo",
                View = new Mahjong.Contracts.Wire.PublicMatchView { SettlementRoundId = "r-tsumo", Board = new Mahjong.Contracts.Wire.PublicBoardView() }
            };
            tsumoSnap.View.Board.Scores.Add(new Mahjong.Contracts.Wire.ScoreView { Seat = 0, Score = 29000 });
            tsumoSnap.View.Board.Scores.Add(new Mahjong.Contracts.Wire.ScoreView { Seat = 1, Score = 23000 });
            tsumoSnap.View.Board.Scores.Add(new Mahjong.Contracts.Wire.ScoreView { Seat = 2, Score = 24000 });
            tsumoSnap.View.Board.Scores.Add(new Mahjong.Contracts.Wire.ScoreView { Seat = 3, Score = 24000 });
            tsumoSnap.View.SettlementEvents.Add(new Mahjong.Contracts.Wire.PublicEventEnvelope
            {
                TsumoWin = new Mahjong.Contracts.Wire.TsumoWin
                {
                    Player = 0,
                    WinTileId = 19,
                    Han = 3,
                    Fu = 30,
                    Score = 4000,
                    Breakdown = new Mahjong.Contracts.Wire.ScoreBreakdownView { DoraCount = 1, UraCount = 1, UraAuthorized = true }
                }
            });
            nav.LastRoundSettlement = new LocalLiteRoundSettlementSummary(
                "r-tsumo", new long[] { 29000, 23000, 24000, 24000 }, new long[] { +4000, -2000, -1000, -1000 });
            presenter.UpdateSessionState(new SessionViewState(1, TableConnectionState.Ready, binding, null, tsumoSnap, null, null, null));
            yield return null;
            StringAssert.Contains("+4000点", presenter.PaymentsText?.text);
            StringAssert.Contains("席位0: 29000点", presenter.NewScoresText?.text);
            StringAssert.Contains("里宝牌", presenter.YakuListText?.text);

            // 2. Draw with Noten-bappu (+3000/-1000) vs missing payment data vs zero delta
            var drawSnap = new Mahjong.Contracts.Wire.PublicSnapshot
            {
                SessionId = "s-sk",
                RoundId = "r-draw-nb",
                View = new Mahjong.Contracts.Wire.PublicMatchView { SettlementRoundId = "r-draw-nb", Board = new Mahjong.Contracts.Wire.PublicBoardView() }
            };
            drawSnap.View.Board.Scores.Add(new Mahjong.Contracts.Wire.ScoreView { Seat = 0, Score = 28000 });
            drawSnap.View.Board.Scores.Add(new Mahjong.Contracts.Wire.ScoreView { Seat = 1, Score = 24000 });
            drawSnap.View.Board.Scores.Add(new Mahjong.Contracts.Wire.ScoreView { Seat = 2, Score = 24000 });
            drawSnap.View.Board.Scores.Add(new Mahjong.Contracts.Wire.ScoreView { Seat = 3, Score = 24000 });
            drawSnap.View.SettlementEvents.Add(new Mahjong.Contracts.Wire.PublicEventEnvelope
            {
                DrawGame = new Mahjong.Contracts.Wire.DrawGame { Reason = "EXHAUSTIVE_DRAW" }
            });
            drawSnap.View.SettlementEvents[0].DrawGame.TenpaiPlayers.Add(0);
            nav.LastRoundSettlement = new LocalLiteRoundSettlementSummary(
                "r-other-round", new long[] { 25000, 25000, 25000, 25000 }, new long[] { 0, 0, 0, 0 });
            presenter.UpdateSessionState(new SessionViewState(2, TableConnectionState.Ready, binding, null, drawSnap, null, null, null));
            yield return null;
            StringAssert.Contains("尚未到达", presenter.PaymentsText?.text);
            StringAssert.Contains("尚未到达", presenter.NewScoresText?.text);

            nav.LastRoundSettlement = new LocalLiteRoundSettlementSummary(
                "r-draw-nb", new long[] { 28000, 24000, 24000, 24000 }, new long[] { +3000, -1000, -1000, -1000 });
            presenter.UpdateSessionState(new SessionViewState(3, TableConnectionState.Ready, binding, null, drawSnap, null, null, null));
            yield return null;
            StringAssert.Contains("+3000点", presenter.PaymentsText?.text);
            StringAssert.Contains("席位0: 28000点", presenter.NewScoresText?.text);

            nav.LastRoundSettlement = new LocalLiteRoundSettlementSummary(
                "r-draw-nb", new long[] { 25000, 25000, 25000, 25000 }, new long[] { 0, 0, 0, 0 });
            presenter.UpdateSessionState(new SessionViewState(4, TableConnectionState.Ready, binding, null, drawSnap, null, null, null));
            yield return null;
            StringAssert.Contains("无点棒变动", presenter.PaymentsText?.text);
        }

        private sealed class RecordingSettlementSummaryNav : IAppNavigation, ILocalLiteMatchNavigation, ILocalLiteRoundSettlementSource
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
            public Task<LocalGameStartResult> StartPreparedLocalMatchAsync(Mahjong.Domain.MatchLength length, string characterId, ILocalLiteOpeningPreparation preparation) =>
                Task.FromResult(LocalGameStartResult.Failed(LocalGameStartResult.UnexpectedFailureCode));
            public Task<LocalGameStartResult> ContinuePreparedLocalMatchAsync(ILocalLiteOpeningPreparation preparation) =>
                Task.FromResult(LocalGameStartResult.Failed(LocalGameStartResult.UnexpectedFailureCode));
        }

        private sealed class RecordingCommandSink : ITableCommandSink
        {
            public bool CanSubmit => true;
            public long Generation => 1;
            public readonly List<ProtocolCommand> Submitted = new List<ProtocolCommand>();
            public Func<ProtocolCommand, TableReceiptResolvedEventArgs?>? OnSyncSubmit { get; set; }
            public event EventHandler<TableReceiptResolvedEventArgs>? ReceiptResolved;
            public void EmitReceipt(TableReceiptResolvedEventArgs receipt) => ReceiptResolved?.Invoke(this, receipt);
            public Task<CommandSubmission> SubmitAsync(ProtocolCommand command, CancellationToken cancellationToken = default)
            {
                Submitted.Add(command);
                var pending = new PendingCommandSnapshot(
                    new IdempotencyKey("p", command.ScopeId!.Value, command.RequestId),
                    command.Kind,
                    "d",
                    command.Payload.Length,
                    true, false, false, null, null, false);
                TableReceiptResolvedEventArgs? syncReceipt = OnSyncSubmit?.Invoke(command);
                if (syncReceipt != null)
                {
                    ReceiptResolved?.Invoke(this, syncReceipt);
                }
                return Task.FromResult(new CommandSubmission(pending, true, false));
            }
        }

        private sealed class TestCoordinatorView : ISessionView
        {
            public SessionViewState Current { get; private set; } = null!;
            public event EventHandler<SessionViewState>? Changed;
            public void Publish(SessionViewState state)
            {
                Current = state;
                Changed?.Invoke(this, state);
            }
        }

        private static void ClickV3SlotForTest(V3TableView v3, int slot)
        {
            var btn = v3.GetOwnSlotButton(slot)!;
            UiInputLifecycle.Instance.NotifySubmit(btn.gameObject);
            btn.onClick.Invoke();
        }

        private static int FindFirstDiscardableV3SlotOrDisplayed(TablePresenter presenter)
        {
            int idx = FindFirstDiscardableDisplayedIndex(presenter);
            if (idx >= 0) return idx;
            var view = presenter.LatestView;
            if (view?.Own?.Decision == null || !view.Own.DrawnTileId.HasValue) return -1;
            var displayedField = typeof(TablePresenter).GetField("_displayedClosedTiles",
                System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic);
            var displayed = displayedField?.GetValue(presenter) as List<uint>;
            if (displayed == null) return -1;
            uint drawnId = view.Own.DrawnTileId.Value;
            foreach (var c in view.Own.Decision.Candidates)
            {
                if (c.Action == PlayerActionKind.DiscardTile && c.TileIds.Count > 0 && c.TileIds[0] == drawnId)
                    return displayed.Count;
            }
            return -1;
        }

        [UnityTest]
        public IEnumerator G2LocalLite_V3Table_PassClick_ValidSubmitRevokedBoundaryAndUnrevokedDrop()
        {
            string tempDir = Path.Combine(Path.GetTempPath(), "p3-d401-" + Guid.NewGuid().ToString("N").Substring(0, 8));
            Directory.CreateDirectory(tempDir);
            LocalLiteRunContext.ResetForTest();
            LocalLiteRunContext.Initialize(Path.Combine(tempDir, "lite-run"), "pass-test", "pass-test", "octopus");
            DestroyExistingAppRoot();
            var app = AppRoot.EnsureInitialized(new AppConfig
            {
                localLiteMode = true,
                localLiteDataRoot = tempDir,
                pumpBarrierTimeoutMs = 5000,
                closeTimeoutMs = 5000,
                cancelObservationMs = 50
            }, null, tempDir);
            try
            {
                ExceptionDispatchInfo? failure = null;
                IEnumerator body = RunPassReconcilerBoundaryBody(app);
                while (true)
                {
                    object? current;
                    try
                    {
                        if (!body.MoveNext()) break;
                        current = body.Current;
                    }
                    catch (Exception ex)
                    {
                        failure = ExceptionDispatchInfo.Capture(ex);
                        break;
                    }
                    yield return current;
                }
                yield return CleanupApp(app, "V3_PASS_RECONCILER_END");
                failure?.Throw();
            }
            finally
            {
                LocalLiteRunContext.ResetForTest();
                if (Directory.Exists(tempDir)) Directory.Delete(tempDir, true);
            }
        }

        private static IEnumerator RunPassReconcilerBoundaryBody(AppRoot app)
        {
            Task<bool> tableTask = app.Router.LoadAsync(SceneId.Table);
            yield return WaitTask(tableTask, 30f);
            Assert.IsTrue(tableTask.Result);
            yield return null;

            TablePresenter presenter = UnityEngine.Object.FindFirstObjectByType<TablePresenter>();
            Assert.IsNotNull(presenter);
            Canvas canvas = presenter.GetComponentInParent<Canvas>();
            Assert.IsNotNull(canvas);

            var sink = new RecordingCommandSink();
            var coordinator = new TestCoordinatorView();
            presenter.ConfigureLocalLitePresentation(true);
            presenter.Bind(sink, app.Router, coordinator);
            presenter.SetUseV3Table(true);
            yield return null;

            var mapper = new PlayerTableProjectionMapper(new SystemTableClientClock());
            var reconciler = new V3RoundActionReconciler();
            sink.ReceiptResolved += (_, e) => reconciler.RecordReceipt(e);
            coordinator.Changed += (_, s) =>
            {
                PlayerTableViewState? proj = s.PlayerSnapshot != null ? mapper.Project(s) : null;
                reconciler.RecordPublication(s, proj);
            };
            presenter.IntentSubmitted += intent => reconciler.RecordSubmission(intent);

            var binding = new TableSessionBinding(
                new SessionId("s-pass"), new RoomId("room-pass"), "t-pass", ProtocolRole.Player, 0,
                new ConnectionEpoch(1), new OwnerEpoch(1), new BindingEpoch(1),
                new RequestScope(new RequestScopeId("sc-pass"), "p0", ProtocolRole.Player, new RoomId("room-pass"), 1000, 2000),
                new StreamBaseline(new StateVersion(1), new EventSeq(1),
                    new StreamCursor(new StreamVersion(1), new ProjectionSeq(1))));

            Mahjong.Contracts.Wire.PlayerSnapshot BuildResponseSnap(string roundId, string? decisionId, string? optionId, long epoch, ulong stateVer, ulong eventSeq, Mahjong.Contracts.Wire.GamePhase phase)
            {
                var priv = new Mahjong.Contracts.Wire.PlayerPrivateView
                {
                    Seat = 0,
                    Control = new Mahjong.Contracts.Wire.PlayerControlView { ControlEpoch = (ulong)epoch, ControlVersion = stateVer }
                };
                for (uint t = 0; t < 13; t++) priv.ClosedTiles.Add(t * 4);
                if (!string.IsNullOrEmpty(decisionId))
                {
                    priv.Decision = new Mahjong.Contracts.Wire.DecisionView
                    {
                        DecisionId = decisionId,
                        ControlEpoch = (ulong)epoch,
                        DeadlineRemainingMs = 20000
                    };
                    priv.Decision.Actions.Add(new Mahjong.Contracts.Wire.LegalActionView
                    {
                        ActionType = (uint)ProtocolActionType.Pass,
                        OptionId = optionId ?? string.Empty
                    });
                }
                var pub = new Mahjong.Contracts.Wire.PublicMatchView
                {
                    Board = new Mahjong.Contracts.Wire.PublicBoardView
                    {
                        Phase = phase,
                        RoundWind = 1,
                        RoundNumber = 1,
                        WallRemaining = 50,
                        CurrentSeat = 1
                    },
                    Session = new Mahjong.Contracts.Wire.PublicSessionSummary()
                };
                pub.Board.DoraIndicators.Add(108u);
                for (int s = 0; s < 4; s++)
                {
                    pub.Board.Scores.Add(new Mahjong.Contracts.Wire.ScoreView { Seat = s, Score = 25000 });
                    pub.Board.Players.Add(new Mahjong.Contracts.Wire.PlayerPublicView { Seat = s, HandCount = 13u });
                }
                if (phase == Mahjong.Contracts.Wire.GamePhase.RoundEnd)
                {
                    pub.SettlementRoundId = roundId;
                    pub.SettlementEvents.Add(new Mahjong.Contracts.Wire.PublicEventEnvelope
                    {
                        RonWin = new Mahjong.Contracts.Wire.RonWin { Winner = 3, Loser = 2, Han = 1, Fu = 30, Score = 1000 }
                    });
                }
                return new Mahjong.Contracts.Wire.PlayerSnapshot
                {
                    SessionId = "s-pass",
                    RoundId = roundId,
                    StateVersion = stateVer,
                    EventSeq = eventSeq,
                    Cursor = new Mahjong.Contracts.Wire.StreamCursor { StreamVersion = stateVer, ProjectionSeq = eventSeq },
                    PublicView = pub,
                    PrivateView = priv
                };
            }

            // 1. Positive case: normal Pass click submits once with matching decision/option/epoch and reconciles.
            coordinator.Publish(new SessionViewState(
                1, TableConnectionState.Ready, binding,
                BuildResponseSnap("r-pass-1", "dec-pass-1", "opt-pass-1", 1, 10, 10, Mahjong.Contracts.Wire.GamePhase.ResponseWindow),
                null, null, null, null, isFullBaseline: true));
            yield return null;
            Canvas.ForceUpdateCanvases();

            var passBtn = GameObject.Find("PassButton");
            Assert.IsNotNull(passBtn);
            var preView1 = presenter.LatestView!;
            V3PreClickMarker marker1 = reconciler.CapturePreClickMarker(presenter);
            RaycastAndClick(canvas, passBtn);

            V3PostClickStatus status1 = reconciler.TryBeginOrDetectRevocation(
                presenter, preView1, PlayerActionKind.Pass, "opt-pass-1", 1, null, null, marker1,
                out var attempt1, out var revoked1, out var fail1);
            Assert.AreEqual(V3PostClickStatus.SubmittedPending, status1, fail1);
            Assert.IsNull(revoked1);
            Assert.AreEqual(1, sink.Submitted.Count);

            var cmd1 = sink.Submitted[0];
            var receipt1 = new TableReceiptResolvedEventArgs(
                new PendingCommandSnapshot(
                    new IdempotencyKey("p", cmd1.ScopeId!.Value, cmd1.RequestId),
                    cmd1.Kind, "d", cmd1.Payload.Length, true, false, false, null, Mahjong.Contracts.ReceiptStatus.Applied, false),
                new OutboxResolution(
                    OutboxDisposition.Applied, Mahjong.Contracts.ReceiptStatus.Applied, string.Empty,
                    new StateVersion(11), new StateVersion(11), new EventSeq(11), 11UL, "d", false));
            sink.EmitReceipt(receipt1);
            coordinator.Publish(new SessionViewState(
                1, TableConnectionState.Ready, binding,
                BuildResponseSnap("r-pass-1", null, null, 1, 11, 11, Mahjong.Contracts.Wire.GamePhase.CheatWindow),
                null, null, null, null));
            yield return null;

            Assert.IsTrue(reconciler.TryReconcile(attempt1!, presenter.LatestView, out var ev1, out var recFail1), recFail1);
            Assert.IsNull(recFail1);
            Assert.AreEqual(11UL, ev1!.CommandVersion);

            // 2. Synchronous already-resolved case: receipt + progression resolve synchronously before TryBeginOrDetectRevocation runs.
            coordinator.Publish(new SessionViewState(
                1, TableConnectionState.Ready, binding,
                BuildResponseSnap("r-pass-1", "dec-pass-2", "opt-pass-2", 2, 12, 12, Mahjong.Contracts.Wire.GamePhase.ResponseWindow),
                null, null, null, null));
            yield return null;
            Canvas.ForceUpdateCanvases();

            var preView2 = presenter.LatestView!;
            V3PreClickMarker marker2 = reconciler.CapturePreClickMarker(presenter);
            sink.OnSyncSubmit = cmd =>
            {
                coordinator.Publish(new SessionViewState(
                    1, TableConnectionState.Ready, binding,
                    BuildResponseSnap("r-pass-1", null, null, 2, 13, 13, Mahjong.Contracts.Wire.GamePhase.CheatWindow),
                    null, null, null, null));
                return new TableReceiptResolvedEventArgs(
                    new PendingCommandSnapshot(
                        new IdempotencyKey("p", cmd.ScopeId!.Value, cmd.RequestId),
                        cmd.Kind, "d", cmd.Payload.Length, true, false, false, null, Mahjong.Contracts.ReceiptStatus.Applied, false),
                    new OutboxResolution(
                        OutboxDisposition.Applied, Mahjong.Contracts.ReceiptStatus.Applied, string.Empty,
                        new StateVersion(13), new StateVersion(13), new EventSeq(13), 13UL, "d", false));
            };
            RaycastAndClick(canvas, passBtn);
            sink.OnSyncSubmit = null;

            V3PostClickStatus status2 = reconciler.TryBeginOrDetectRevocation(
                presenter, preView2, PlayerActionKind.Pass, "opt-pass-2", 2, null, null, marker2,
                out var attempt2, out _, out var fail2);
            Assert.AreEqual(V3PostClickStatus.SubmittedAlreadyResolved, status2, fail2);
            Assert.IsTrue(reconciler.TryReconcile(attempt2!, presenter.LatestView, out var ev2, out var recFail2), recFail2);
            Assert.AreEqual(13UL, ev2!.CommandVersion);

            // 3. Timing negative: authoritative RoundEnd (Ron) arrives at screenshot/click boundary; click emits nothing and is proven revoked.
            coordinator.Publish(new SessionViewState(
                1, TableConnectionState.Ready, binding,
                BuildResponseSnap("r-pass-2", "dec-pass-3", "opt-pass-3", 3, 20, 20, Mahjong.Contracts.Wire.GamePhase.ResponseWindow),
                null, null, null, null, isFullBaseline: true));
            yield return null;
            Canvas.ForceUpdateCanvases();

            int subCountBeforeRevoked = sink.Submitted.Count;
            var preView3 = presenter.LatestView!;
            V3PreClickMarker marker3 = reconciler.CapturePreClickMarker(presenter);

            // Authoritative AI Ron resolves the round right before click lands (PassButton deactivated / raycast hits Background).
            coordinator.Publish(new SessionViewState(
                1, TableConnectionState.Ready, binding,
                BuildResponseSnap("r-pass-2", null, null, 3, 21, 21, Mahjong.Contracts.Wire.GamePhase.RoundEnd),
                null, null, null, null));
            Assert.IsFalse(passBtn.activeInHierarchy, "Authoritative RoundEnd must hide PassButton immediately.");
            Assert.IsTrue(
                reconciler.IsAuthoritativelyRevokedWithoutSubmission(presenter, preView3, "opt-pass-3", marker3, out var preRevoked3),
                "Inactive target after RoundEnd must be proven authoritatively revoked without submission.");
            Assert.AreEqual(PlayerGamePhase.RoundEnd, preRevoked3!.LatestPhase);

            // Even if a UI click / OnActionButtonClicked lands on the stale presenter callback, zero SubmitAction is emitted.
            UiInputLifecycle.Instance.NotifySubmit(passBtn);
            presenter.OnActionButtonClicked(PlayerActionKind.Pass);
            yield return null;

            Assert.AreEqual(subCountBeforeRevoked, sink.Submitted.Count, "Revoked Pass click must emit zero SubmitAction commands.");
            V3PostClickStatus status3 = reconciler.TryBeginOrDetectRevocation(
                presenter, preView3, PlayerActionKind.Pass, "opt-pass-3", 3, null, null, marker3,
                out var attempt3, out var revoked3, out var fail3);
            Assert.AreEqual(V3PostClickStatus.RevokedWithoutSubmission, status3, fail3);
            Assert.IsNull(attempt3);
            Assert.IsNotNull(revoked3);
            Assert.AreEqual(PlayerGamePhase.RoundEnd, revoked3!.LatestPhase);

            // Next round starts cleanly without any carried-over click.
            coordinator.Publish(new SessionViewState(
                1, TableConnectionState.Ready, binding,
                BuildResponseSnap("r-pass-3", "dec-pass-4", "opt-pass-4", 4, 30, 30, Mahjong.Contracts.Wire.GamePhase.ResponseWindow),
                null, null, null, null, isFullBaseline: true));
            yield return null;
            Assert.AreEqual(subCountBeforeRevoked, sink.Submitted.Count, "Round transition must not emit delayed Pass from previous round.");

            // 4. Negative control: unrevoked active decision with zero submission MUST fail with PENDING_INTENT_MISSING.
            var preView4 = presenter.LatestView!;
            V3PreClickMarker marker4 = reconciler.CapturePreClickMarker(presenter);
            V3PostClickStatus status4 = reconciler.TryBeginOrDetectRevocation(
                presenter, preView4, PlayerActionKind.Pass, "opt-pass-4", 4, null, null, marker4,
                out var attempt4, out var revoked4, out var fail4);
            Assert.AreEqual(V3PostClickStatus.Failed, status4);
            Assert.IsNull(attempt4);
            Assert.IsNull(revoked4);
            StringAssert.Contains("PENDING_INTENT_MISSING", fail4);
        }
    }
}
