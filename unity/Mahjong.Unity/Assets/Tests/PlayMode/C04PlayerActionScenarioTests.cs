#nullable enable
using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Threading;
using System.Threading.Tasks;
using Mahjong.Client;
using Mahjong.Contracts;
using Mahjong.Unity.App;
using Mahjong.Unity.Table;
using Mahjong.Unity.UI;
using Mahjong.Unity.UI.Prototype;
using Mahjong.Unity.UI.Session;
using NUnit.Framework;
using UnityEngine;
using UnityEngine.SceneManagement;
using UnityEngine.TestTools;
using UnityEngine.EventSystems;
using UnityEngine.UI;

namespace Mahjong.Unity.Tests.PlayMode
{
    /// <summary>Real LocalHost/Client action-path regression; never a scripted channel.</summary>
    public sealed class C04PlayerActionScenarioTests
    {
        [UnityTest] public IEnumerator DealerTsumo_FixedPlayerActionAndTerminalWinAreApplied() => RunCase("C04-G1-02", "dealer-tsumo", PlayerActionKind.DeclareTsumo, ProtocolEventType.TsumoWin);
        [UnityTest] public IEnumerator Pon_FixedPlayerActionIsAppliedAndVisible() => RunCase("C04-G2-01", "pon", PlayerActionKind.DeclarePon, ProtocolEventType.PonDeclared);
        [UnityTest] public IEnumerator Pon_RealLocalHostV3ContinuesThroughHandCutAndNextSeat() => RunCase("C04-G2-01", "pon", PlayerActionKind.DeclarePon, ProtocolEventType.PonDeclared, true);
        [UnityTest] public IEnumerator Pon_RealLocalHostV3UsesUiForCallAndHandCut() => RunUiPonChain();
        [UnityTest] public IEnumerator Chi_FixedPlayerActionIsAppliedAndVisible() => RunCase("C04-G2-02", "chi", PlayerActionKind.DeclareChi, ProtocolEventType.ChiDeclared);
        [UnityTest] public IEnumerator Riichi_FixedPlayerActionIsAppliedAndVisible() => RunCase("C04-G2-03", "riichi", PlayerActionKind.DeclareRiichi, ProtocolEventType.RiichiDeclared);
        [UnityTest] public IEnumerator ClosedKan_FixedPlayerActionAndReplacementDrawAreApplied() => RunCase("C04-G2-04", "closed-kan", PlayerActionKind.DeclareKan, ProtocolEventType.KanDeclared);
        [UnityTest] public IEnumerator ClosedKan_RealLocalHostV3UsesSameCommandRinshan() => RunCase("C04-G2-04", "closed-kan", PlayerActionKind.DeclareKan, ProtocolEventType.KanDeclared, true);

        private static IEnumerator RunUiPonChain()
        {
            if (AppRoot.Instance != null) UnityEngine.Object.DestroyImmediate(AppRoot.Instance.gameObject);
            yield return null;
            EditorGameViewScope? gameView = Application.isBatchMode ? null : new EditorGameViewScope();
            if (gameView != null) yield return null;
            string dataRoot = Path.Combine(Application.temporaryCachePath, "c04-ui-" + Guid.NewGuid().ToString("N"));
            LocalTableChannelFactory.EnablePlayerActionScenario("pon");
            AppRoot app = AppRoot.EnsureInitialized(new AppConfig(), null, dataRoot);
            try
            {
                AsyncOperation boot = SceneManager.LoadSceneAsync("Boot", LoadSceneMode.Single);
                while (!boot.isDone) yield return null;
                float deadline = Time.realtimeSinceStartup + 45f;
                while (app.Router.CurrentScene != SceneId.Menu && Time.realtimeSinceStartup < deadline) yield return null;
                Assert.AreEqual(SceneId.Menu, app.Router.CurrentScene);
                UiInputLifecycle.Instance.OnResume(); UiInputLifecycle.Instance.OnFocusGained(); Assert.IsTrue(Click("PlayButton"));
                while (app.Router.CurrentScene != SceneId.Lobby && Time.realtimeSinceStartup < deadline) yield return null;
                Assert.AreEqual(SceneId.Lobby, app.Router.CurrentScene);
                UiInputLifecycle.Instance.OnResume(); UiInputLifecycle.Instance.OnFocusGained(); Assert.IsTrue(Click("StartLocalGameButton"));
                deadline = Time.realtimeSinceStartup + 60f;
                while (app.Router.CurrentScene != SceneId.Table && Time.realtimeSinceStartup < deadline) yield return null;
                Assert.AreEqual(SceneId.Table, app.Router.CurrentScene);
                SessionCoordinator? coordinator = app.Composition.SessionCoordinator;
                while ((coordinator == null || coordinator.Current.State != TableConnectionState.Ready || coordinator.Current.PlayerSnapshot == null) && Time.realtimeSinceStartup < deadline)
                { yield return null; coordinator = app.Composition.SessionCoordinator; }
                Assert.IsNotNull(coordinator); Assert.AreEqual(TableConnectionState.Ready, coordinator!.Current.State);
                LocalLiteRunContext.ResetForTest();
                LocalLiteRunContext.Initialize(Path.Combine(dataRoot, "lite-run"), "test", "test", "c04-ui-pon");
                var presenter = UnityEngine.Object.FindFirstObjectByType<TablePresenter>(); Assert.IsNotNull(presenter);
                UiInputLifecycle.Instance.OnResume(); UiInputLifecycle.Instance.OnFocusGained();
                presenter!.ClearSmokeFocusSuspensionForInputOverride();
                presenter!.ConfigureLocalLitePresentation(true); presenter.SetUseV3Table(true); yield return null;
                var v3 = presenter.V3TableView!; Assert.IsNotNull(v3);
                var mapper = new PlayerTableProjectionMapper(new SystemTableClientClock());
                PlayerTableViewState before = mapper.Project(coordinator.Current);
                Assert.IsNotNull(Candidate(before, PlayerActionKind.DeclarePon));
                Assert.IsTrue(before.Seat(3)!.Discards.Any(d => d.TileId == 2));
                var receipts = new List<TableReceiptResolvedEventArgs>();
                var visible = new List<TableVisibleEvent>();
                var visibleTimes = new List<(TableVisibleEvent ev, long monoMs)>();
                var eventRows = new List<string>();
                EventHandler<TableReceiptResolvedEventArgs> onReceipt = (_, e) => receipts.Add(e);
                string shots = Path.Combine(Environment.GetEnvironmentVariable("V3_SCREENSHOT_DIR") ?? dataRoot, "real-localhost-ui-pon");
                Directory.CreateDirectory(shots);
                var captureType = Application.isBatchMode ? null : Type.GetType("UnityEngine.ScreenCapture, UnityEngine.ScreenCaptureModule", throwOnError: true)!;
                var captureTexture = captureType?.GetMethod("CaptureScreenshotAsTexture", BindingFlags.Public | BindingFlags.Static, null, Type.EmptyTypes, null);
                var pendingShots = new List<(string name, Texture2D texture, string row, long sampled)>();
                void Shot(string stage)
                {
                    string name = stage + "-" + Time.frameCount.ToString("D6") + ".png";
                    long sampled = (long)(Time.realtimeSinceStartupAsDouble * 1000.0);
                    var texture = (Texture2D)captureTexture!.Invoke(null, null)!;
                    Assert.IsNotNull(texture, "The actual framebuffer capture must succeed.");
                    pendingShots.Add((name, texture, name + "," + DateTimeOffset.UtcNow.ToString("o") + "," + Time.frameCount + "," + sampled, sampled));
                }
                IEnumerator CaptureFrame(string stage)
                {
                    if (Application.isBatchMode) { yield return null; yield break; }
                    yield return new WaitForEndOfFrame(); Shot(stage);
                }
                var ponEntities = new List<uint>();
                var ponTracks = new List<V3MotionTrack>();
                var motionScheduler = (V3MotionScheduler)typeof(V3TableView).GetField("_motions", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(v3)!;
                EventHandler<SessionViewState> onState = (_, e) =>
                {
                    foreach (var item in e.VisibleEventBatch.PlayableEvents)
                    {
                        visible.Add(item);
                        long evMs = (long)(Time.realtimeSinceStartupAsDouble * 1000.0);
                        visibleTimes.Add((item, evMs));
                        eventRows.Add($"{item.EventSeq},{item.CommandVersion},{DateTimeOffset.UtcNow:o},{evMs},{Time.frameCount},{item.Type},{item.Seat},{(item.TileIds.Count > 0 ? item.TileId.ToString() : string.Empty)}");
                        if (item.Type == ProtocolEventType.PonDeclared && item.Seat == 0 && ponEntities.Count == 0)
                        {
                            for (int i = 0; i < v3.ActiveMotionCount; i++)
                                if (v3.GetActiveMotion(i).Kind == V3MotionKind.Pon) ponEntities.Add(v3.GetActiveMotion(i).TileId);
                            ponTracks.AddRange(motionScheduler.Tracks.Where(t => t.Plan.Kind == V3MotionKind.Pon));
                        }
                    }
                };
                coordinator.ReceiptResolved += onReceipt; coordinator.Changed += onState;
                var pon = (Button)typeof(TablePresenter).GetField("_ponButton", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(presenter)!;
                deadline = Time.realtimeSinceStartup + 10f;
                while ((!pon.gameObject.activeInHierarchy || !pon.interactable) && Time.realtimeSinceStartup < deadline) yield return null;
                Assert.IsTrue(pon.gameObject.activeInHierarchy && pon.interactable, "The real response control must be rendered and enabled.");
                yield return CaptureFrame("00-source-river");
                if (!Application.isBatchMode && pendingShots.Count > 0)
                    File.WriteAllBytes(Path.Combine(shots, pendingShots[0].name), ImageConversion.EncodeToPNG(pendingShots[0].texture));
                RaycastClick(pon.gameObject);
                deadline = Time.realtimeSinceStartup + 30f;
                while (mapper.Project(coordinator.Current).OwnMelds.Count == 0 && Time.realtimeSinceStartup < deadline) yield return null;
                var after = mapper.Project(coordinator.Current); Assert.AreEqual(1, after.OwnMelds.Count);
                Assert.IsFalse(after.Seat(3)!.Discards.Any(d => d.TileId == 2), "The called physical tile must leave the source river exactly once.");
                Assert.AreEqual(3, ponEntities.Count, "Capture all three physical tracks at the confirmed event, not only a start counter.");
                CollectionAssert.AreEquivalent(new uint[] { 0, 1, 2 }, ponEntities);
                Assert.AreEqual(3, ponTracks.Count);
                long started = ponTracks[0].StartedMilliseconds;
                Assert.IsTrue(ponTracks.All(t => t.StartedMilliseconds == started && t.Plan.DurationMilliseconds == 260));
                while ((long)(Time.realtimeSinceStartupAsDouble * 1000.0) - started < 25) yield return null;
                yield return CaptureFrame("01-pon-start");
                long earlyNow = Application.isBatchMode ? (long)(Time.realtimeSinceStartupAsDouble * 1000.0) : pendingShots.Last().sampled;
                Assert.That(earlyNow - started, Is.InRange(20L, 95L), "The early frame must be sampled while the call is beginning.");
                while ((long)(Time.realtimeSinceStartupAsDouble * 1000.0) - started < 100) yield return null;
                if (Application.isBatchMode) yield return null; else yield return new WaitForEndOfFrame();
                long middleNow = (long)(Time.realtimeSinceStartupAsDouble * 1000.0);
                long middleElapsed = middleNow - started;
                Assert.That(middleElapsed, Is.InRange(80L, 220L), "Measure a real in-flight frame, without modifying the Canvas or encoding in the event callback.");
                Assert.AreEqual(3, motionScheduler.Tracks.Count(t => t.Plan.Kind == V3MotionKind.Pon));
                Assert.AreEqual(motionScheduler.Tracks.Count, motionScheduler.Tracks.Select(t => t.Plan.TileId).Distinct().Count(),
                    "Each physical entity may have at most one motion track.");
                var hideMeld = typeof(V3TableGraphic).GetMethod("IsMeldGroupHidden", BindingFlags.Instance | BindingFlags.NonPublic)!;
                Assert.IsTrue((bool)hideMeld.Invoke(v3.Graphic, new object[] { 0, 0 })!, "The static meld must be hidden during movement.");
                var hideHand = typeof(V3TableGraphic).GetMethod("IsHandSlotHidden", BindingFlags.Instance | BindingFlags.NonPublic)!;
                foreach (var track in motionScheduler.Tracks.Where(t => t.Plan.Kind == V3MotionKind.HandReorder))
                    Assert.IsTrue((bool)hideHand.Invoke(v3.Graphic, new object[] { track.Plan.RiverIndex })!, "A moving hand entity cannot also appear in its static slot.");
                foreach (var track in ponTracks)
                {
                    var sample = track.Sample(middleNow);
                    Assert.IsTrue(sample.DynamicOwnsTile); Assert.That(sample.Progress, Is.InRange(.1f, .9f));
                    Assert.Greater(Math.Abs(sample.Pose.A.X - track.Plan.Start.A.X) + Math.Abs(sample.Pose.A.Y - track.Plan.Start.A.Y), .01f);
                    Assert.Greater(Math.Abs(sample.Pose.A.X - track.Plan.End.A.X) + Math.Abs(sample.Pose.A.Y - track.Plan.End.A.Y), .01f);
                }
                if (!Application.isBatchMode)
                {
                    Shot("02-pon-middle"); middleNow = pendingShots.Last().sampled;
                    Assert.That(middleNow - started, Is.InRange(80L, 220L));
                    Assert.IsTrue(ponTracks.All(t => t.Sample(middleNow).DynamicOwnsTile));
                }
                while (v3.HasActiveMotion) yield return null;
                yield return CaptureFrame("03-pon-end-11");
                Assert.IsFalse((bool)hideMeld.Invoke(v3.Graphic, new object[] { 0, 0 })!);
                Assert.AreEqual(11, v3.CurrentState!.Hand.Count); Assert.AreEqual(-1, v3.CurrentState.Drawn);
                Assert.IsTrue(receipts.Any(e => e.Resolution.Disposition == OutboxDisposition.Applied && e.Resolution.CommandVersion.HasValue &&
                    visible.Any(v => v.Type == ProtocolEventType.PonDeclared && v.CommandVersion == e.Resolution.CommandVersion.Value.Value)));
                var displayed = new List<uint>(); PlayerTableV3Mapper.BuildDisplayedClosedTiles(after.Own!, true, displayed);
                int cutSlot = displayed.IndexOf(72u);
                Assert.GreaterOrEqual(cutSlot, 0, "Un-intercepted 1p (72) must exist in the 11-tile hand.");
                uint selected = displayed[cutSlot]; int nextBefore = after.Seat(1)!.Discards.Count;
                var slot = v3.GetOwnSlotButton(cutSlot)!; Assert.IsTrue(slot.interactable);
                RaycastClick(slot.gameObject);
                Assert.IsNotNull(presenter.InteractionState.Selection.Action);
                Assert.AreEqual(selected, presenter.InteractionState.Selection.Action!.TileIds[0]);
                yield return CaptureFrame("04-selected");
                RaycastClick(slot.gameObject);
                deadline = Time.realtimeSinceStartup + 30f;
                while (!visible.Any(v => v.Type == ProtocolEventType.TileDiscarded && v.Seat == 0 && v.TileId == selected) && Time.realtimeSinceStartup < deadline) yield return null;
                var cut = visible.Single(v => v.Type == ProtocolEventType.TileDiscarded && v.Seat == 0 && v.TileId == selected);
                while (!receipts.Any(e => e.Resolution.Disposition == OutboxDisposition.Applied && e.Resolution.CommandVersion.HasValue && e.Resolution.CommandVersion.Value.Value == cut.CommandVersion) &&
                       Time.realtimeSinceStartup < deadline) yield return null;
                Assert.IsTrue(receipts.Any(e => e.Resolution.Disposition == OutboxDisposition.Applied && e.Resolution.CommandVersion.HasValue && e.Resolution.CommandVersion.Value.Value == cut.CommandVersion));
                while (v3.CurrentState!.Hand.Count != 10 && Time.realtimeSinceStartup < deadline) yield return null;
                Assert.AreEqual(10, v3.CurrentState!.Hand.Count, "The confirmed hand cut must reach the production V3 view.");
                var cutTrack = motionScheduler.Tracks.FirstOrDefault(t => t.Plan.Kind == V3MotionKind.Discard && t.Plan.TileId == selected);
                Assert.IsNotNull(cutTrack,
                    "The confirmed physical hand tile must have its own discard trajectory.");
                while ((long)(Time.realtimeSinceStartupAsDouble * 1000.0) - cutTrack!.StartedMilliseconds < 50) yield return null;
                Assert.IsTrue(cutTrack!.Sample((long)(Time.realtimeSinceStartupAsDouble * 1000.0)).DynamicOwnsTile);
                yield return CaptureFrame("05-hand-cut");
                long cutMs = visibleTimes.Single(x => ReferenceEquals(x.ev, cut)).monoMs;
                deadline = Time.realtimeSinceStartup + 10f;
                PlayerTableViewState next = mapper.Project(coordinator.Current);
                while ((!visible.Any(v => v.CommandVersion > cut.CommandVersion && v.Seat == 1 && v.Type == ProtocolEventType.TileDiscarded) ||
                        (next.Seat(1)?.Discards.Count ?? 0) <= nextBefore) &&
                       Time.realtimeSinceStartup < deadline)
                {
                    yield return null;
                    next = mapper.Project(coordinator.Current);
                }
                var nextSeatCut = visibleTimes.FirstOrDefault(x => x.ev.CommandVersion > cut.CommandVersion && x.ev.Seat == 1 && x.ev.Type == ProtocolEventType.TileDiscarded);
                Assert.IsNotNull(nextSeatCut.ev, "True next-seat (Seat 1) must discard after un-intercepted hand cut.");
                long cutToNextMs = nextSeatCut.monoMs - cutMs;
                Assert.GreaterOrEqual(cutToNextMs, 0L);
                Assert.Less(cutToNextMs, 4000L, "True next-seat Seat 1 discard after hand-cut must not wait on a 23s idle turn timeout.");
                Assert.AreEqual(nextBefore + 1, next.Seat(1)!.Discards.Count);
                Assert.AreEqual(nextSeatCut.ev.TileId, next.Seat(1)!.Discards.Last().TileId);
                yield return CaptureFrame("06-next-seat");
                coordinator.ReceiptResolved -= onReceipt; coordinator.Changed -= onState;
                File.WriteAllText(Path.Combine(shots, "events.csv"), "event_seq,command_version,utc,monotonic_ms,frame,type,seat,tile_id\n" + string.Join("\n", eventRows) + "\n");
                File.WriteAllText(Path.Combine(shots, "frames.csv"), "file,utc,frame,monotonic_ms\n" + string.Join("\n", pendingShots.Select(s => s.row)) + "\n");
                File.WriteAllText(Path.Combine(shots, "motion.csv"), "entity,start_ms,early_ms,middle_ms,duration_ms,start_x,start_y,early_x,early_y,middle_x,middle_y,end_x,end_y\n" +
                    string.Join("\n", ponTracks.Select(t => { var e = t.Sample(earlyNow).Pose; var p = t.Sample(middleNow).Pose; return $"{t.Plan.TileId},{t.StartedMilliseconds},{earlyNow},{middleNow},{t.Plan.DurationMilliseconds},{t.Plan.Start.A.X},{t.Plan.Start.A.Y},{e.A.X},{e.A.Y},{p.A.X},{p.A.Y},{t.Plan.End.A.X},{t.Plan.End.A.Y}"; })) + "\n");
                foreach (var shot in pendingShots) { File.WriteAllBytes(Path.Combine(shots, shot.name), ImageConversion.EncodeToPNG(shot.texture)); UnityEngine.Object.Destroy(shot.texture); }
                yield return null;
            }
            finally
            {
                LocalTableChannelFactory.DisablePlayerActionScenarioForTest(); LocalLiteRunContext.ResetForTest();
                try { _ = app.Composition.ShutdownAsync("C04_UI_PON_END"); } catch { }
                UnityEngine.Object.DestroyImmediate(app.gameObject);
                gameView?.Dispose();
            }
        }

        private sealed class EditorGameViewScope : IDisposable
        {
            private readonly object _group;
            private readonly object _window;
            private readonly PropertyInfo _selected;
            private readonly MethodInfo _remove;
            private readonly int _original;
            private readonly int _added;
            public EditorGameViewScope()
            {
                Type editorWindow = Type.GetType("UnityEditor.EditorWindow, UnityEditor.CoreModule", true)!;
                Assembly editor = editorWindow.Assembly;
                Type sizes = editor.GetType("UnityEditor.GameViewSizes", true)!;
                object instance = sizes.GetProperty("instance", BindingFlags.Public | BindingFlags.Static | BindingFlags.FlattenHierarchy)!.GetValue(null)!;
                Type groupType = editor.GetType("UnityEditor.GameViewSizeGroupType", true)!;
                _group = sizes.GetMethod("GetGroup")!.Invoke(instance, new[] { Enum.Parse(groupType, "Standalone") })!;
                _added = (int)_group.GetType().GetMethod("GetBuiltinCount")!.Invoke(_group, null)! +
                    (int)_group.GetType().GetMethod("GetCustomCount")!.Invoke(_group, null)!;
                Type sizeType = editor.GetType("UnityEditor.GameViewSize", true)!;
                Type sizeKind = editor.GetType("UnityEditor.GameViewSizeType", true)!;
                object size = Activator.CreateInstance(sizeType, BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic,
                    null, new object[] { Enum.Parse(sizeKind, "FixedResolution"), 1280, 720, "R5 motion capture" }, null)!;
                _group.GetType().GetMethod("AddCustomSize")!.Invoke(_group, new[] { size });
                _remove = _group.GetType().GetMethod("RemoveCustomSize")!;
                Type gameView = editor.GetType("UnityEditor.GameView", true)!;
                _window = editorWindow.GetMethod("GetWindow", new[] { typeof(Type) })!.Invoke(null, new object[] { gameView })!;
                _selected = gameView.GetProperty("selectedSizeIndex", BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public)!;
                _original = (int)_selected.GetValue(_window)!;
                _selected.SetValue(_window, _added);
            }
            [System.Runtime.InteropServices.DllImport("user32.dll")]
            private static extern bool SetForegroundWindow(IntPtr window);
            public void Focus()
            {
                // Ask Windows to activate this test's own Editor window; the caller
                // still waits for Application.isFocused and fails if activation is denied.
                IntPtr handle = System.Diagnostics.Process.GetCurrentProcess().MainWindowHandle;
                if (handle != IntPtr.Zero) SetForegroundWindow(handle);
                _window.GetType().GetMethod("Focus", BindingFlags.Instance | BindingFlags.Public)!.Invoke(_window, null);
            }
            public void Dispose() { _selected.SetValue(_window, _original); _remove.Invoke(_group, new object[] { _added }); }
        }

        private static void RaycastClick(GameObject target)
        {
            UiInputLifecycle.Instance.OnResume(); UiInputLifecycle.Instance.OnFocusGained(); Canvas.ForceUpdateCanvases();
            var rect = (RectTransform)target.transform; var canvas = target.GetComponentInParent<Canvas>();
            Camera? camera = canvas.renderMode == RenderMode.ScreenSpaceOverlay ? null : canvas.worldCamera;
            var pointer = new PointerEventData(EventSystem.current) { position = RectTransformUtility.WorldToScreenPoint(camera, rect.TransformPoint(rect.rect.center)),
                pointerId = -1, button = PointerEventData.InputButton.Left, eligibleForClick = true };
            var hits = new List<RaycastResult>(); EventSystem.current.RaycastAll(pointer, hits);
            Assert.IsNotEmpty(hits); Assert.IsTrue(hits[0].gameObject == target || hits[0].gameObject.transform.IsChildOf(target.transform),
                $"The visible control {target.name} must be the actual raycast hit; first={hits[0].gameObject.name}, point={pointer.position}, screen={Screen.width}x{Screen.height}, canvas={canvas.renderMode}, active={target.activeInHierarchy}, interactable={target.GetComponent<Button>()?.interactable}, rect={rect.rect}, anchor={rect.anchoredPosition}.");
            ExecuteEvents.Execute(target, pointer, ExecuteEvents.pointerDownHandler);
            ExecuteEvents.Execute(target, pointer, ExecuteEvents.pointerUpHandler);
            ExecuteEvents.Execute(target, pointer, ExecuteEvents.pointerClickHandler);
        }

        private static IEnumerator RunCase(string caseId, string scenario, PlayerActionKind action, ProtocolEventType requiredEvent, bool verifyV3Chain = false)
        {
            AppRoot? previous = AppRoot.Instance;
            if (previous != null) UnityEngine.Object.DestroyImmediate(previous.gameObject);
            yield return null;
            string dataRoot = Path.Combine(Application.temporaryCachePath, "c04-playmode-" + Guid.NewGuid().ToString("N"));
            LocalTableChannelFactory.EnablePlayerActionScenario(scenario);
            AppRoot app = AppRoot.EnsureInitialized(new AppConfig(), null, dataRoot);
            try
            {
                AsyncOperation bootLoad = SceneManager.LoadSceneAsync("Boot", LoadSceneMode.Single);
                Assert.IsNotNull(bootLoad, "The frozen enabled Boot scene must be loadable by the real application entry point.");
                while (!bootLoad!.isDone) yield return null;
                float deadline = Time.realtimeSinceStartup + 30f;
                while (app.Router.CurrentScene != SceneId.Menu && Time.realtimeSinceStartup < deadline) yield return null;
                Assert.AreEqual(SceneId.Menu, app.Router.CurrentScene);
                Assert.IsTrue(Click("PlayButton"));
                deadline = Time.realtimeSinceStartup + 45f;
                while (app.Router.CurrentScene != SceneId.Lobby && Time.realtimeSinceStartup < deadline) yield return null;
                Assert.AreEqual(SceneId.Lobby, app.Router.CurrentScene);
                Assert.IsTrue(Click("StartLocalGameButton"));
                deadline = Time.realtimeSinceStartup + 60f;
                while (app.Router.CurrentScene != SceneId.Table && Time.realtimeSinceStartup < deadline) yield return null;
                Assert.AreEqual(SceneId.Table, app.Router.CurrentScene);

                SessionCoordinator? coordinator = app.Composition.SessionCoordinator;
                deadline = Time.realtimeSinceStartup + 45f;
                while ((coordinator == null || coordinator.Current.State != TableConnectionState.Ready || coordinator.Current.PlayerSnapshot == null) &&
                       Time.realtimeSinceStartup < deadline)
                {
                    yield return null;
                    coordinator = app.Composition.SessionCoordinator;
                }
                Assert.IsNotNull(coordinator);
                Assert.AreEqual(TableConnectionState.Ready, coordinator!.Current.State);

                TablePresenter? v3Presenter = null; int motionBefore = 0;
                var actualKanTracks = new List<uint>(); uint? actualRinshanTrack = null;
                var kanMotionAudit = new List<string>();
                ulong? actualKanCommand = null, actualRinshanCommand = null;
                EventHandler<SessionViewState>? observeKan = null;
                void CaptureOwnKanTracks()
                {
                    if (!actualKanCommand.HasValue || !actualRinshanCommand.HasValue || v3Presenter?.V3TableView == null) return;
                    for (int i = 0; i < v3Presenter.V3TableView.ActiveMotionCount; i++)
                    {
                        var track = v3Presenter.V3TableView.GetActiveMotion(i);
                        if (track.Kind == V3MotionKind.Kan && !actualKanTracks.Contains(track.TileId)) actualKanTracks.Add(track.TileId);
                        if (track.Kind == V3MotionKind.RinshanDraw) actualRinshanTrack = track.TileId;
                    }
                }
                if (verifyV3Chain)
                {
                    v3Presenter = UnityEngine.Object.FindFirstObjectByType<TablePresenter>();
                    Assert.IsNotNull(v3Presenter);
                    v3Presenter!.ConfigureLocalLitePresentation(true); v3Presenter.SetUseV3Table(true);
                    yield return null;
                    if (Application.isBatchMode)
                    {
                        // Batch has no focusable game window; exercise the active-view
                        // scheduling contract using the existing test lifecycle seam.
                        UiInputLifecycle.Instance.OnResume(); UiInputLifecycle.Instance.OnFocusGained();
                        v3Presenter.ClearSmokeFocusSuspensionForInputOverride();
                    }
                    Assert.IsNotNull(v3Presenter.V3TableView);
                    v3Presenter.V3TableView!.PublicCallDiagnostic += (seq, ordinal, seat, phase, reason, frame) =>
                    { if (seat == 0) kanMotionAudit.Add($"{seq}/{ordinal}/{phase}/{reason}"); };
                    motionBefore = v3Presenter.V3TableView!.MotionStartedCount;
                    if (action == PlayerActionKind.DeclareKan)
                    {
                        observeKan = (_, state) =>
                        {
                            foreach (var ev in state.VisibleEventBatch.PlayableEvents)
                            {
                                if (ev.Seat != 0) continue;
                                if (ev.Type == ProtocolEventType.KanDeclared) actualKanCommand = ev.CommandVersion;
                                if (ev.Type == ProtocolEventType.RinshanDraw) actualRinshanCommand = ev.CommandVersion;
                                if (ev.Type == ProtocolEventType.KanDeclared || ev.Type == ProtocolEventType.RinshanDraw)
                                    kanMotionAudit.Add($"{ev.Type}/{ev.EventSeq}/{ev.EventOrdinal}:v3={v3Presenter.IsV3TableActive}:" +
                                        $"motions={v3Presenter.V3TableView!.ActiveMotionCount}:started={v3Presenter.V3TableView.MotionStartedCount}:" +
                                        $"focused={Application.isFocused}:paused={UiInputLifecycle.Instance.IsPaused}");
                            }
                            CaptureOwnKanTracks();
                        };
                        coordinator.Changed += observeKan;
                    }
                }

                var mapper = new PlayerTableProjectionMapper(new SystemTableClientClock());
                var factory = new TableCommandIntentFactory(new SystemTableClientClock());
                PlayerTableViewState view = mapper.Project(coordinator.Current);
                PlayerLegalActionState? candidate = Candidate(view, action);
                deadline = Time.realtimeSinceStartup + 30f;
                while (candidate == null && Time.realtimeSinceStartup < deadline)
                {
                    yield return null;
                    coordinator = app.Composition.SessionCoordinator;
                    if (coordinator == null) break;
                    view = mapper.Project(coordinator.Current);
                    candidate = Candidate(view, action);
                }
                Assert.IsNotNull(candidate, "The fixed legal candidate must come from the accepted Player snapshot.");
                Assert.AreEqual(0, view.Identity.Seat);
                var baselineSnapshot = coordinator.Current.PlayerSnapshot!;

                string requestId = "c04-playmode-" + caseId + "-1";
                var owner = new TableCommandOwnerContext(new RequestId(requestId), new RequestScopeId(view.Identity.ScopeId),
                    new StateVersion(view.Identity.StateVersion), new OwnerEpoch(view.Identity.OwnerEpoch));
                TableCommandIntent intent = factory.CreateSubmitAction(view, candidate!, owner);
                using var observer = new ConfirmedVisibleEventObserver(coordinator);
                EventHandler<TableReceiptResolvedEventArgs> receiptHandler = (_, args) => observer.RecordReceipt(args);
                coordinator.ReceiptResolved += receiptHandler;
                observer.BeginAction(coordinator.Current, requestId, view.Identity.ScopeId, action);
                Task<CommandSubmission> submit = coordinator.SubmitAsync(intent.Command, CancellationToken.None);
                deadline = Time.realtimeSinceStartup + 45f;
                while (!submit.IsCompleted && Time.realtimeSinceStartup < deadline) yield return null;
                Assert.IsTrue(submit.IsCompleted && !submit.IsFaulted && submit.Result.Sent);

                ConfirmedVisibleActionEvent? confirmed = null;
                while (confirmed == null && Time.realtimeSinceStartup < deadline)
                {
                    confirmed = observer.TryGetConfirmation();
                    yield return null;
                }
                coordinator.ReceiptResolved -= receiptHandler;
                Assert.IsTrue(observer.HasAppliedReceipt, observer.ReceiptSummary);
                Assert.IsNotNull(confirmed, "Applied without the corresponding visible action event must fail.");
                Assert.AreEqual(requiredEvent, confirmed!.Event.Type);
                Assert.AreEqual(0, confirmed.Event.Seat);
                Assert.AreEqual(view.Identity.RoundId, confirmed.Batch.RoundId);
                Assert.AreEqual(view.Identity.ScopeId, confirmed.Batch.ScopeId);
                Assert.AreEqual(view.Identity.BindingEpoch, confirmed.Batch.BindingEpoch);
                if (action == PlayerActionKind.DeclareKan)
                {
                    deadline = Time.realtimeSinceStartup + 15f;
                    PlayerTableViewState after = mapper.Project(coordinator.Current);
                    while (after.Own?.DrawnTileId == null && Time.realtimeSinceStartup < deadline)
                    {
                        yield return null;
                        after = mapper.Project(coordinator.Current);
                    }
                    Assert.IsNotNull(after.Own?.DrawnTileId, "Closed Kan must be followed by the authority's replacement draw.");
                    Assert.AreEqual(73u, after.Own!.DrawnTileId);
                    Assert.AreEqual(PlayerMeldKind.ClosedKan, after.OwnMelds[0].Kind);
                    CollectionAssert.AreEquivalent(new uint[] { 0, 1, 2, 3 }, after.OwnMelds[0].TileIds);
                    Assert.IsFalse(ContainsAny(after.Own!.ClosedTiles, new uint[] { 0, 1, 2, 3 }),
                        "Kan entities must leave the closed hand in the authoritative post-state.");
                    if (verifyV3Chain)
                    {
                        Assert.IsNotNull(actualKanCommand); Assert.AreEqual(actualKanCommand, actualRinshanCommand);
                        float motionDeadline = Time.realtimeSinceStartup + 3f;
                        while ((actualKanTracks.Count < 4 || !actualRinshanTrack.HasValue) && Time.realtimeSinceStartup < motionDeadline)
                        { CaptureOwnKanTracks(); yield return null; }
                        CollectionAssert.AreEquivalent(new uint[] { 0, 1, 2, 3 }, actualKanTracks, string.Join("|", kanMotionAudit));
                        Assert.AreEqual(73u, actualRinshanTrack);
                        coordinator.Changed -= observeKan;
                    }
                }
                else if (action == PlayerActionKind.DeclareRiichi)
                {
                    Assert.IsTrue(coordinator.Current.PlayerSnapshot!.PublicView.Board.Players[0].Riichi);
                    Assert.AreEqual(1u, coordinator.Current.PlayerSnapshot.PublicView.Board.RiichiSticks);
                    Assert.AreEqual(25_000L, baselineSnapshot.PublicView.Board.Scores[0].Score);
                    Assert.AreEqual(24_000L, coordinator.Current.PlayerSnapshot.PublicView.Board.Scores[0].Score);
                }
                else if (action == PlayerActionKind.DeclarePon || action == PlayerActionKind.DeclareChi)
                {
                    Assert.AreEqual(action == PlayerActionKind.DeclarePon ? PlayerMeldKind.Pon : PlayerMeldKind.Chi,
                        mapper.Project(coordinator.Current).OwnMelds[0].Kind);
                    uint[] expectedTiles = action == PlayerActionKind.DeclarePon ? new uint[] { 0, 1, 2 } : new uint[] { 0, 4, 8 };
                    PlayerTableViewState after = mapper.Project(coordinator.Current);
                    CollectionAssert.AreEquivalent(expectedTiles, after.OwnMelds[0].TileIds);
                    Assert.IsFalse(ContainsAny(after.Own!.ClosedTiles, expectedTiles),
                        "Claimed entities must leave the closed hand in the authoritative post-state.");
                    if (verifyV3Chain)
                    {
                        Assert.IsNotNull(v3Presenter?.V3TableView);
                        Assert.Greater(v3Presenter!.V3TableView!.MotionStartedCount, motionBefore,
                            "The real confirmed Pon must start the V3 production trajectory.");
                        Assert.AreEqual(11, v3Presenter.V3TableView.CurrentState!.Hand.Count);
                        Assert.AreEqual(-1, v3Presenter.V3TableView.CurrentState.Drawn);
                        int nextSeatDiscardsBefore = after.Seat(1)?.Discards.Count ?? 0;
                        deadline = Time.realtimeSinceStartup + 30f;
                        PlayerLegalActionState? PickDiscard(PlayerTableViewState st) =>
                            string.Equals(scenario, "pon", StringComparison.Ordinal)
                                ? st.Own?.Decision?.Candidates.FirstOrDefault(c => c.Action == PlayerActionKind.DiscardTile && c.TileIds.Contains(72u))
                                    ?? Candidate(st, PlayerActionKind.DiscardTile)
                                : Candidate(st, PlayerActionKind.DiscardTile);
                        PlayerLegalActionState? discard = PickDiscard(after);
                        while (discard == null && Time.realtimeSinceStartup < deadline)
                        {
                            yield return null; after = mapper.Project(coordinator.Current); discard = PickDiscard(after);
                        }
                        Assert.IsNotNull(discard); Assert.Greater(discard!.TileIds.Count, 0);
                        uint discarded = string.Equals(scenario, "pon", StringComparison.Ordinal) && discard.TileIds.Contains(72u)
                            ? 72u
                            : discard.TileIds[0];
                        Assert.IsTrue(ContainsAny(after.Own!.ClosedTiles, new[] { discarded }));
                        string discardRequest = requestId + "-hand-cut";
                        var discardOwner = new TableCommandOwnerContext(new RequestId(discardRequest), new RequestScopeId(after.Identity.ScopeId),
                            new StateVersion(after.Identity.StateVersion), new OwnerEpoch(after.Identity.OwnerEpoch));
                        TableCommandIntent discardIntent = factory.CreateSubmitAction(after, discard, discardOwner);
                        using var discardObserver = new ConfirmedVisibleEventObserver(coordinator);
                        EventHandler<TableReceiptResolvedEventArgs> discardReceipt = (_, args) => discardObserver.RecordReceipt(args);
                        coordinator.ReceiptResolved += discardReceipt;
                        discardObserver.BeginAction(coordinator.Current, discardRequest, after.Identity.ScopeId, PlayerActionKind.DiscardTile);
                        Task<CommandSubmission> discardSubmit = coordinator.SubmitAsync(discardIntent.Command, CancellationToken.None);
                        while (!discardSubmit.IsCompleted && Time.realtimeSinceStartup < deadline) yield return null;
                        Assert.IsTrue(discardSubmit.IsCompleted && !discardSubmit.IsFaulted && discardSubmit.Result.Sent);
                        ConfirmedVisibleActionEvent? cut = null;
                        while (cut == null && Time.realtimeSinceStartup < deadline) { cut = discardObserver.TryGetConfirmation(); yield return null; }
                        coordinator.ReceiptResolved -= discardReceipt;
                        Assert.IsTrue(discardObserver.HasAppliedReceipt, discardObserver.ReceiptSummary);
                        Assert.IsNotNull(cut); Assert.AreEqual(ProtocolEventType.TileDiscarded, cut!.Event.Type);
                        Assert.AreEqual(discarded, cut.Event.Payload.TileIds[0]);
                        deadline = Time.realtimeSinceStartup + 30f;
                        PlayerTableViewState next = mapper.Project(coordinator.Current);
                        while ((next.Seat(1) == null || next.Seat(1)!.Discards.Count <= nextSeatDiscardsBefore) && Time.realtimeSinceStartup < deadline)
                        { yield return null; next = mapper.Project(coordinator.Current); }
                        Assert.IsNotNull(next.Seat(1)); Assert.AreEqual(nextSeatDiscardsBefore + 1, next.Seat(1)!.Discards.Count, "The next seat must actually discard after the hand cut.");
                    }
                }
                else if (action == PlayerActionKind.DeclareTsumo)
                {
                    CollectionAssert.AreEquivalent(new uint[] { 12 }, confirmed.Event.Payload.TileIds);
                    Assert.AreEqual(0, confirmed.Event.Seat);
                    Assert.AreEqual(view.Identity.RoundId, confirmed.Batch.RoundId);
                }
            }
            finally
            {
                LocalTableChannelFactory.DisablePlayerActionScenarioForTest();
                if (verifyV3Chain) LocalLiteRunContext.ResetForTest();
                try { _ = app.Composition.ShutdownAsync("C04_PLAYMODE_END"); } catch { }
                UnityEngine.Object.DestroyImmediate(app.gameObject);
            }
        }

        private static PlayerLegalActionState? Candidate(PlayerTableViewState view, PlayerActionKind kind)
        {
            if (view.Own?.Decision == null || view.Identity.Seat != 0) return null;
            foreach (PlayerLegalActionState candidate in view.Own.Decision.Candidates)
            {
                if (candidate.Action == kind && (kind != PlayerActionKind.DeclareKan || candidate.OptionId.StartsWith("closed-kan-", StringComparison.Ordinal)))
                    return candidate;
            }
            return null;
        }

        private static bool Click(string name)
        {
            GameObject? target = GameObject.Find(name);
            UnityEngine.UI.Button? button = target != null ? target.GetComponent<UnityEngine.UI.Button>() : null;
            if (button == null || !button.interactable) return false;
            button.onClick.Invoke();
            return true;
        }

        private static bool ContainsAny(System.Collections.Generic.IReadOnlyList<uint> actual, uint[] expected)
        {
            for (int i = 0; i < actual.Count; i++)
                for (int j = 0; j < expected.Length; j++)
                    if (actual[i] == expected[j]) return true;
            return false;
        }
    }
}
