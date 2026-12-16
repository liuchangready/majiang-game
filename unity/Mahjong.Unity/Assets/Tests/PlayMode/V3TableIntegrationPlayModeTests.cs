#nullable enable
using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Runtime.ExceptionServices;
using System.Threading.Tasks;
using Mahjong.Client;
using Mahjong.Domain;
using Mahjong.Unity.App;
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

                // 1. Default V3 felt, perspective, and central compass active; old seat/compass hidden.
                Assert.IsTrue(presenter.IsV3TableActive, "V3 table must be active by default in G2 Local Lite.");
                V3TableView? v3 = presenter.V3TableView;
                Assert.IsNotNull(v3);
                Assert.IsNotNull(v3!.FeltImage?.sprite, "V3 felt sprite must be loaded.");
                Assert.IsNotNull(v3.Graphic);
                Assert.IsTrue(v3.Graphic!.Perspective, "Table perspective must be enabled by default.");
                Assert.IsFalse(v3.Graphic.RenderOwnHand, "V3TableGraphic must not double-render own hand in Phase 1.");
                Assert.IsFalse(v3.Graphic.raycastTarget, "V3TableGraphic must not intercept clicks.");
                Assert.IsFalse(v3.FeltImage!.raycastTarget, "V3FeltBackground must not intercept clicks.");

                Assert.IsFalse(GameObject.Find("RoundStatusText")?.activeSelf ?? false, "Legacy RoundStatusText must be hidden when V3 is active.");
                Assert.IsFalse(GameObject.Find("WallRemainingText")?.activeSelf ?? false, "Legacy WallRemainingText must be hidden when V3 is active.");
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

                // Require the fixed opening to have discardable own tiles, drawn tile, and active CheatPanel (fail loudly otherwise).
                var handPanel = presenter.transform.Find("OwnHandPanel");
                Assert.IsNotNull(handPanel, "OwnHandPanel must exist.");
                var firstTileBtn = handPanel!.Find("HandTile_0")?.GetComponent<Button>();
                Assert.IsNotNull(firstTileBtn, "HandTile_0 must exist.");
                Assert.IsTrue(firstTileBtn!.gameObject.activeInHierarchy, "HandTile_0 must be active.");
                Assert.IsTrue(HasAction(presenter.LatestView!.Own!.Decision, PlayerActionKind.DiscardTile),
                    "Fixed legal opening scenario must expose DiscardTile candidates.");
                Assert.IsTrue(presenter.LatestView.Own.DrawnTileId.HasValue,
                    "Fixed opening scenario must include an active drawn tile.");

                var drawnBtn = handPanel.Find("DrawnTile")?.GetComponent<Button>()
                               ?? GameObject.Find("DrawnTile")?.GetComponent<Button>();
                Assert.IsNotNull(drawnBtn, "DrawnTile must exist.");
                Assert.IsTrue(drawnBtn!.gameObject.activeInHierarchy, "DrawnTile must be active in fixed opening.");

                // D-01-02: Verify two-segment standing tile top edge (yellow back, white player-facing side) on real hand & drawn tile.
                AssertTwoToneStandingCap(canvas, firstTileBtn.transform, "HandTile_0");
                AssertTwoToneStandingCap(canvas, drawnBtn.transform, "DrawnTile");

                // Verify CheatPanel & interactive controls are active and clickable before aspect-ratio checks.
                GameObject? cheatPanel = GameObject.Find("CheatPanel");
                Assert.IsNotNull(cheatPanel, "CheatPanel must exist in fixed G2 Local Lite match.");
                Assert.IsTrue(cheatPanel!.activeInHierarchy, "CheatPanel must be visible in fixed opening.");
                Vector2 v3CheatPanelPos = ((RectTransform)cheatPanel.transform).anchoredPosition;
                Vector2 v3CheatPanelSize = ((RectTransform)cheatPanel.transform).sizeDelta;

                int candidateIndex = FindFirstDiscardableDisplayedIndex(presenter);
                Assert.GreaterOrEqual(candidateIndex, 0, "At least one displayed tile must be discardable in fixed opening.");
                Button tileBtn = handPanel.Find($"HandTile_{candidateIndex}")!.GetComponent<Button>();
                RaycastAndClick(canvas, tileBtn.gameObject);
                yield return null;
                Assert.IsTrue(presenter.InteractionState.Selection.HasSelection, "Hand tile click must select tile without V3 interception.");

                AssertAllV3ButtonsHitTestInLiveCanvas(canvas);

                // Capture & validate 1280x720 (no wall overlap, all controls hit-testable)
                AssertAndCaptureAspectRatio(canvas, presenter, v3, 1280, 720, Path.Combine(shotDir, "01-lite-v3-1280x720.png"));

                // Second click commits discard through Client -> Authority projection refresh
                RaycastAndClick(canvas, tileBtn.gameObject);
                float waitDiscard = Time.realtimeSinceStartup + 15f;
                while (Time.realtimeSinceStartup < waitDiscard &&
                       presenter.LatestView!.Seat(ownSeat)!.Discards.Count == initialDiscardCount)
                {
                    yield return null;
                }
                Assert.Greater(presenter.LatestView!.Seat(ownSeat)!.Discards.Count, initialDiscardCount, "Real discard must succeed.");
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
                Assert.AreEqual(v3CheatPanelPos, ((RectTransform)cheatPanel.transform).anchoredPosition,
                    "Returning to V3 must reapply non-overlapping CheatPanel position.");
                AssertTwoToneStandingCap(canvas, firstTileBtn.transform, "HandTile_0_Restored");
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
                    "CancelSelectionButton", "DrawnTile"
                };
                foreach (string name in controlNames)
                {
                    Transform? t = presenter.transform.Find(name) ?? GameObject.Find(name)?.transform;
                    if (t == null || !t.gameObject.activeInHierarchy) continue;
                    Rect ctrlScreen = GetScreenRect((RectTransform)t, cam, width, height);
                    Assert.IsFalse(ctrlScreen.Overlaps(leftWallScreen), $"{width}x{height} {name} {ctrlScreen} overlaps LeftWall {leftWallScreen}");
                    Assert.IsFalse(ctrlScreen.Overlaps(topWallScreen), $"{width}x{height} {name} {ctrlScreen} overlaps TopWall {topWallScreen}");
                    Assert.IsFalse(ctrlScreen.Overlaps(rightWallScreen), $"{width}x{height} {name} {ctrlScreen} overlaps RightWall {rightWallScreen}");
                    Assert.IsFalse(ctrlScreen.Overlaps(compassScreen), $"{width}x{height} {name} {ctrlScreen} overlaps Compass {compassScreen}");
                }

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

                RenderTexture.active = rt;
                var tex = new Texture2D(width, height, TextureFormat.RGB24, false);
                tex.ReadPixels(new Rect(0, 0, width, height), 0, 0);
                tex.Apply();
                File.WriteAllBytes(path, ImageConversion.EncodeToPNG(tex));
                UnityEngine.Object.DestroyImmediate(tex);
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

        private static void AssertTwoToneStandingCap(Canvas canvas, Transform tileTransform, string label)
        {
            Transform? backEdge = tileTransform.Find("V3TileTopBackEdge");
            Transform? frontEdge = tileTransform.Find("V3TileTopFrontEdge");
            Assert.IsNotNull(backEdge, $"{label} must create V3TileTopBackEdge.");
            Assert.IsNotNull(frontEdge, $"{label} must create V3TileTopFrontEdge.");
            Assert.IsTrue(backEdge!.gameObject.activeInHierarchy, $"{label} V3TileTopBackEdge must be active.");
            Assert.IsTrue(frontEdge!.gameObject.activeInHierarchy, $"{label} V3TileTopFrontEdge must be active.");

            var backImg = backEdge.GetComponent<Image>();
            var frontImg = frontEdge.GetComponent<Image>();
            Assert.IsNotNull(backImg);
            Assert.IsNotNull(frontImg);
            Assert.IsFalse(backImg!.raycastTarget, $"{label} V3TileTopBackEdge must not intercept raycasts.");
            Assert.IsFalse(frontImg!.raycastTarget, $"{label} V3TileTopFrontEdge must not intercept raycasts.");

            // Back side = yellow (R > G > B), player-facing side = white (high R, G, B).
            Assert.Greater(backImg.color.r, backImg.color.g, $"{label} back edge must be yellow.");
            Assert.Greater(backImg.color.g, backImg.color.b, $"{label} back edge must be yellow.");
            Assert.Greater(frontImg.color.r, 0.9f, $"{label} player-facing edge must be white.");
            Assert.Greater(frontImg.color.g, 0.9f, $"{label} player-facing edge must be white.");
            Assert.Greater(frontImg.color.b, 0.9f, $"{label} player-facing edge must be white.");

            Camera? cam = canvas.renderMode == RenderMode.ScreenSpaceOverlay ? null : canvas.worldCamera;
            var backRt = (RectTransform)backEdge;
            var frontRt = (RectTransform)frontEdge;
            Vector2 backScreen = RectTransformUtility.WorldToScreenPoint(cam, backRt.TransformPoint(backRt.rect.center));
            Vector2 frontScreen = RectTransformUtility.WorldToScreenPoint(cam, frontRt.TransformPoint(frontRt.rect.center));
            Assert.Greater(backScreen.y, frontScreen.y, $"{label} yellow back cap must sit above white player-facing cap.");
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

                RenderTexture.active = rt;
                var tex = new Texture2D(width, height, TextureFormat.RGB24, false);
                tex.ReadPixels(new Rect(0, 0, width, height), 0, 0);
                tex.Apply();
                File.WriteAllBytes(path, ImageConversion.EncodeToPNG(tex));
                UnityEngine.Object.DestroyImmediate(tex);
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
    }
}
