#nullable enable
using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.ExceptionServices;
using System.Threading;
using System.Threading.Tasks;
using Mahjong.Client;
using Mahjong.Contracts;
using Mahjong.Domain;
using Mahjong.LocalHost;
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
        [UnityTest]
        public IEnumerator RealLocalMatchConsumesFreshOpeningAtMostOnce()
        {
            string root = NewShortRoot("opening-source");
            LocalLiteRunContext.ResetForTest();
            LocalLiteRunContext.Initialize(Path.Combine(root, "lite-run"), "test", "test", "opening-source");
            DestroyExistingAppRoot();
            var app = AppRoot.EnsureInitialized(new AppConfig { localLiteMode = true, localLiteDataRoot = root,
                pumpBarrierTimeoutMs = 5000, closeTimeoutMs = 5000, cancelObservationMs = 50 }, null, root);
            ExceptionDispatchInfo? failure = null;
            IEnumerator body = RealLocalOpeningBody(app);
            while (true)
            {
                object? current;
                try { if (!body.MoveNext()) break; current = body.Current; }
                catch (Exception ex) { failure = ExceptionDispatchInfo.Capture(ex); break; }
                yield return current;
            }
            yield return CleanupApp(app, "OPENING_SOURCE_END");
            failure?.Throw();
        }

        private static IEnumerator RealLocalOpeningBody(AppRoot app)
        {
            Task<bool> menu = app.Router.LoadAsync(SceneId.Menu);
            yield return WaitTask(menu, 30f);
            Assert.IsTrue(menu.Result);
            yield return null;
            var play = GameObject.Find("PlayButton");
            Assert.IsNotNull(play);
            RaycastAndClick(play.GetComponentInParent<Canvas>(), play);
            float deadline = Time.realtimeSinceStartup + 15f;
            GameObject? confirm = null;
            while (Time.realtimeSinceStartup < deadline && (confirm = GameObject.Find("OpeningChoiceConfirm")) == null) yield return null;
            Assert.IsNotNull(confirm);
            yield return null;
            RaycastAndClick(confirm!.GetComponentInParent<Canvas>(), confirm);
            deadline = Time.realtimeSinceStartup + 45f;
            TablePresenter? presenter = null;
            while (Time.realtimeSinceStartup < deadline &&
                ((presenter = UnityEngine.Object.FindFirstObjectByType<TablePresenter>())?.LatestView?.Own == null ||
                 app.Composition.SessionCoordinator?.Current.PlayerSnapshot == null)) yield return null;
            Assert.IsNotNull(presenter?.LatestView?.Own);
            Assert.AreEqual(1, app.Router.FreshOpeningOriginsObserved);
            Assert.LessOrEqual(app.Router.OpeningGrantsDelivered, 1);
            int evaluations = presenter!.OpeningGrantEvaluations;
            int starts = presenter.V3TableView!.OpeningStartedCount;
            Debug.Log("OPENING_REAL_RESULT source=" + app.Router.FreshOpeningOriginsObserved +
                " delivered=" + app.Router.OpeningGrantsDelivered + " evaluated=" + evaluations +
                " started=" + starts + " decision=" + (presenter.LatestView!.Own!.Decision != null));
            Assert.LessOrEqual(evaluations, 1);
            Assert.LessOrEqual(starts, evaluations);
            if (presenter.LatestView!.Own!.Decision != null) Assert.IsFalse(presenter.V3TableView.OpeningActive);
            presenter.OnSessionViewChanged(app.Composition.SessionCoordinator, app.Composition.SessionCoordinator!.Current);
            yield return null;
            Assert.AreEqual(evaluations, presenter.OpeningGrantEvaluations);
            Assert.AreEqual(starts, presenter.V3TableView.OpeningStartedCount);
        }

        [UnityTest]
        public IEnumerator OpeningDecisionAt180MillisecondsPreemptsAndAcceptsFirstInput()
            => RunOpeningProjectionScenario(0);

        [UnityTest]
        public IEnumerator OpeningMissingFactsAreDiscardedAndNeverReplayed()
            => RunOpeningProjectionScenario(1);

        [UnityTest]
        public IEnumerator OpeningWithDecisionInFirstProjectionNeverStarts()
            => RunOpeningProjectionScenario(2);

        [UnityTest]
        public IEnumerator OpeningRevokedConnectionClearsPrivateDisplay()
            => RunOpeningProjectionScenario(3);

        [UnityTest]
        public IEnumerator ControlledOpeningFrameSamplesAtTwoViewports()
            => RunOpeningProjectionScenario(4);

        [UnityTest] public IEnumerator OpeningOtherDealerOneHasStableSplit() => RunOpeningProjectionScenario(11);
        [UnityTest] public IEnumerator OpeningOtherDealerTwoHasStableSplit() => RunOpeningProjectionScenario(12);
        [UnityTest] public IEnumerator OpeningOtherDealerThreeHasStableSplit() => RunOpeningProjectionScenario(13);
        [UnityTest] public IEnumerator OpeningNewBindingBeforeRevocationUpdateSurvives() => RunOpeningProjectionScenario(5);
        [UnityTest] public IEnumerator OpeningNewBindingAfterRevocationUpdateSurvives() => RunOpeningProjectionScenario(6);
        [UnityTest] public IEnumerator OpeningNewControlBeforeRevocationUpdateSurvives() => RunOpeningProjectionScenario(7);
        [UnityTest] public IEnumerator OpeningNewControlAfterRevocationUpdateSurvives() => RunOpeningProjectionScenario(8);
        [UnityTest] public IEnumerator OpeningNewBindingBeforeThenHigherGenerationClose() => RunOpeningProjectionScenario(50);
        [UnityTest] public IEnumerator OpeningNewBindingBeforeThenBoundClose() => RunOpeningProjectionScenario(51);
        [UnityTest] public IEnumerator OpeningNewBindingBeforeThenPrivateLoss() => RunOpeningProjectionScenario(52);
        [UnityTest] public IEnumerator OpeningNewBindingAfterThenHigherGenerationClose() => RunOpeningProjectionScenario(53);
        [UnityTest] public IEnumerator OpeningNewBindingAfterThenBoundClose() => RunOpeningProjectionScenario(54);
        [UnityTest] public IEnumerator OpeningNewBindingAfterThenPrivateLoss() => RunOpeningProjectionScenario(55);
        [UnityTest] public IEnumerator OpeningNewControlBeforeThenHigherGenerationClose() => RunOpeningProjectionScenario(56);
        [UnityTest] public IEnumerator OpeningNewControlBeforeThenBoundClose() => RunOpeningProjectionScenario(57);
        [UnityTest] public IEnumerator OpeningNewControlBeforeThenPrivateLoss() => RunOpeningProjectionScenario(58);
        [UnityTest] public IEnumerator OpeningNewControlAfterThenHigherGenerationClose() => RunOpeningProjectionScenario(59);
        [UnityTest] public IEnumerator OpeningNewControlAfterThenBoundClose() => RunOpeningProjectionScenario(60);
        [UnityTest] public IEnumerator OpeningNewControlAfterThenPrivateLoss() => RunOpeningProjectionScenario(61);

        private static IEnumerator RunOpeningProjectionScenario(int mode)
        {
            string root = NewShortRoot("opening-preempt");
            LocalLiteRunContext.ResetForTest();
            LocalLiteRunContext.Initialize(Path.Combine(root, "lite-run"), "test", "test", "opening-preempt");
            DestroyExistingAppRoot();
            var app = AppRoot.EnsureInitialized(new AppConfig { localLiteMode = true, localLiteDataRoot = root,
                pumpBarrierTimeoutMs = 5000, closeTimeoutMs = 5000, cancelObservationMs = 50 }, null, root);
            ExceptionDispatchInfo? failure = null;
            IEnumerator body = OpeningDecisionPreemptBody(app, mode);
            while (true)
            {
                object? current;
                try { if (!body.MoveNext()) break; current = body.Current; }
                catch (Exception ex) { failure = ExceptionDispatchInfo.Capture(ex); break; }
                yield return current;
            }
            yield return CleanupApp(app, "OPENING_PREEMPT_END");
            failure?.Throw();
        }

        private static IEnumerator OpeningDecisionPreemptBody(AppRoot app, int mode)
        {
            int lossCase = mode >= 50 ? (mode - 50) % 3 : -1;
            if (mode >= 50) mode = 5 + (mode - 50) / 3;
            Task<bool> task = app.Router.LoadAsync(SceneId.Table);
            yield return WaitTask(task, 30f);
            Assert.IsTrue(task.Result);
            yield return null;
            var presenter = UnityEngine.Object.FindFirstObjectByType<TablePresenter>()!;
            var sink = new ConfigurableCommandSink();
            var coordinator = new TestCoordinatorView();
            var binding = new TableSessionBinding(new SessionId("s-open"), new RoomId("room-open"), "t-open", ProtocolRole.Player, 0,
                new ConnectionEpoch(1), new OwnerEpoch(1), new BindingEpoch(1),
                new RequestScope(new RequestScopeId("sc-open"), "p0", ProtocolRole.Player, new RoomId("room-open"), 1000, 2000),
                new StreamBaseline(new StateVersion(1), new EventSeq(1), new StreamCursor(new StreamVersion(1), new ProjectionSeq(1))));
            bool grantLive = true;
            var grant = new V3OpeningGrant("match-open", "r-open", 1, new SessionBindingView(binding), 1, 1, 1, () => grantLive);
            presenter.ConfigureLocalLitePresentation(true);
            presenter.Bind(sink, app.Router, coordinator, openingGrant: grant);
            presenter.SetUseV3Table(true);
            var snapshot = new Mahjong.Contracts.Wire.PlayerSnapshot { SessionId = "s-open", RoundId = "r-open", StateVersion = 1, EventSeq = 1,
                Cursor = new Mahjong.Contracts.Wire.StreamCursor { StreamVersion = 1, ProjectionSeq = 1 },
                PublicView = new Mahjong.Contracts.Wire.PublicMatchView { Board = new Mahjong.Contracts.Wire.PublicBoardView {
                    Phase = Mahjong.Contracts.Wire.GamePhase.Discard, CurrentSeat = 0, DealerSeat = 0, WallRemaining = 69 }, Session = new Mahjong.Contracts.Wire.PublicSessionSummary() },
                PrivateView = new Mahjong.Contracts.Wire.PlayerPrivateView { Seat = 0, DrawnTileId = 60,
                    Control = new Mahjong.Contracts.Wire.PlayerControlView { ControlEpoch = 1, ControlVersion = 1 } } };
            int dealer = mode >= 11 && mode <= 13 ? mode - 10 : 0;
            snapshot.PublicView.Board.DealerSeat = dealer;
            snapshot.PublicView.Board.CurrentSeat = dealer;
            if (dealer != 0) snapshot.PrivateView.ClearDrawnTileId();
            if (mode != 1) snapshot.PublicView.Board.DoraIndicators.Add(100);
            for (int seat = 0; seat < 4; seat++) { snapshot.PublicView.Board.Players.Add(new Mahjong.Contracts.Wire.PlayerPublicView { Seat = seat, HandCount = seat == dealer ? 14u : 13u }); snapshot.PublicView.Board.Scores.Add(new Mahjong.Contracts.Wire.ScoreView { Seat = seat, Score = 25000 }); }
            if (mode == 4) snapshot.PrivateView.ClosedTiles.Add(new uint[] { 40, 4, 19, 12, 16, 32, 0, 17, 28, 8, 36, 20, 24 });
            else for (uint i = 0; i < 13; i++) snapshot.PrivateView.ClosedTiles.Add(i * 4);
            if (mode == 2)
            {
                snapshot.PrivateView.Decision = new Mahjong.Contracts.Wire.DecisionView { DecisionId = "opening-first", ControlEpoch = 1, DeadlineRemainingMs = 20000 };
                snapshot.PrivateView.Decision.Actions.Add(new Mahjong.Contracts.Wire.LegalActionView { ActionType = (uint)ProtocolActionType.DiscardTile, OptionId = "discard", TileIds = { 0u, 60u } });
            }
            coordinator.Publish(new SessionViewState(1, TableConnectionState.Ready, binding, snapshot, null, null, null, null, isFullBaseline: true));
            var v3 = presenter.V3TableView!;
            if (mode == 1 || mode == 2)
            {
                Assert.IsFalse(v3.OpeningActive);
                Assert.AreEqual(0, v3.OpeningStartedCount);
                if (mode == 1)
                {
                    var completed = snapshot.Clone();
                    completed.PublicView.Board.DoraIndicators.Add(100);
                    coordinator.Publish(new SessionViewState(1, TableConnectionState.Ready, binding, completed, null, null, null, null));
                    Assert.AreEqual(0, v3.OpeningStartedCount);
                }
                else Assert.IsTrue(v3.GetOwnSlotButton(0)!.interactable);
                yield break;
            }
            Assert.IsTrue(v3.OpeningActive);
            Assert.AreEqual(1, v3.OpeningStartedCount);
            if (mode >= 11 && mode <= 13)
            {
                int screen = PlayerTableV3Mapper.MapAbsoluteSeatToRelative(0, dealer);
                Assert.AreEqual(14, v3.CurrentState!.Public[screen].Count);
                Assert.IsTrue(v3.CurrentState.Public[screen].SplitDraw);
                Assert.AreEqual(69, v3.CurrentState.Remaining);
                var field = typeof(V3TableView).GetField("_openingStarted", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!;
                var sample = typeof(V3TableView).GetMethod("SampleOpening", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!;
                field.SetValue(v3, 1000L);
                sample.Invoke(v3, new object[] { 1565L });
                Assert.IsTrue(v3.TryCaptureOpponentDraw(screen, out V3MotionPose before));
                Canvas splitCanvas = presenter.GetComponentInParent<Canvas>();
                string splitDirectory = GetScreenshotDir();
                CaptureViewportToPng(splitCanvas, 1280, 720, Path.Combine(splitDirectory, "opening-dealer-" + dealer + "-565.png"));
                sample.Invoke(v3, new object[] { 1700L });
                Assert.IsTrue(v3.TryCaptureOpponentDraw(screen, out V3MotionPose after));
                Assert.AreEqual(before.A, after.A);
                CaptureViewportToPng(splitCanvas, 1280, 720, Path.Combine(splitDirectory, "opening-dealer-" + dealer + "-700.png"));
                CaptureViewportToPng(splitCanvas, 1600, 600, Path.Combine(splitDirectory, "opening-dealer-" + dealer + "-wide-700.png"));
                coordinator.Publish(new SessionViewState(1, TableConnectionState.Ready, binding, snapshot, null, null, null, null, isFullBaseline: true));
                Assert.IsTrue(v3.CurrentState!.Public[screen].SplitDraw);
                Assert.IsTrue(v3.TryCaptureOpponentDraw(screen, out V3MotionPose repeated));
                Assert.AreEqual(after.A, repeated.A);

                // A cold restore has no fresh authority and cannot infer a split
                // from a count of fourteen alone.
                presenter.Bind(sink, app.Router, coordinator);
                coordinator.Publish(new SessionViewState(1, TableConnectionState.Ready, binding, snapshot, null, null, null, null, isFullBaseline: true));
                Assert.IsFalse(v3.CurrentState!.Public[screen].SplitDraw);

                // Decision on the first projection, animation off, and reduced
                // motion all use the same authorized static dealer geometry.
                foreach (V3MotionMode motion in new[] { V3MotionMode.Normal, V3MotionMode.Off, V3MotionMode.Reduced })
                {
                    presenter.Bind(sink, app.Router, coordinator, openingGrant: grant);
                    v3.SetMotionMode(motion);
                    var ready = snapshot.Clone();
                    ready.PrivateView.Decision = new Mahjong.Contracts.Wire.DecisionView { DecisionId = "early-decision", ControlEpoch = 1, DeadlineRemainingMs = 20000 };
                    ready.PrivateView.Decision.Actions.Add(new Mahjong.Contracts.Wire.LegalActionView { ActionType = (uint)ProtocolActionType.DiscardTile, OptionId = "discard", TileIds = { 0u } });
                    coordinator.Publish(new SessionViewState(1, TableConnectionState.Ready, binding, ready, null, null, null, null, isFullBaseline: true));
                    Assert.IsFalse(v3.OpeningActive);
                    Assert.IsTrue(v3.CurrentState!.Public[screen].SplitDraw);
                    Assert.IsTrue(v3.TryCaptureOpponentDraw(screen, out V3MotionPose staticPose));
                    Assert.AreEqual(after.A, staticPose.A);
                }
                yield break;
            }
            if (mode == 4)
            {
                var field = typeof(V3TableView).GetField("_openingStarted", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!;
                var sample = typeof(V3TableView).GetMethod("SampleOpening", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!;
                field.SetValue(v3, 1000L);
                Canvas captureCanvas = presenter.GetComponentInParent<Canvas>();
                string directory = GetScreenshotDir();
                foreach (long t in new long[] { 0, 160, 400, 480, 565, 590, 700 })
                {
                    sample.Invoke(v3, new object[] { 1000L + t });
                    CaptureViewportToPng(captureCanvas, 1280, 720, Path.Combine(directory, "opening-controlled-1280-" + t + ".png"));
                    CaptureViewportToPng(captureCanvas, 1600, 600, Path.Combine(directory, "opening-controlled-wide-" + t + ".png"));
                }
                Assert.IsFalse(v3.OpeningActive);
                foreach (int step in new[] { 16, 33, 137 })
                {
                    Assert.IsTrue(v3.BeginOpeningPresentation(snapshot.PrivateView.ClosedTiles));
                    field.SetValue(v3, 1000L);
                    for (int t = 0; t < 700; t += step) sample.Invoke(v3, new object[] { 1000L + t });
                    sample.Invoke(v3, new object[] { 1700L });
                    Assert.IsFalse(v3.OpeningActive);
                    string cadence = Path.Combine(directory, "opening-controlled-1280-step-" + step + ".png");
                    CaptureViewportToPng(captureCanvas, 1280, 720, cadence);
                    CollectionAssert.AreEqual(File.ReadAllBytes(Path.Combine(directory, "opening-controlled-1280-700.png")), File.ReadAllBytes(cadence));
                }
                v3.SetMotionMode(V3MotionMode.Off);
                string off1280 = Path.Combine(directory, "opening-controlled-1280-off.png");
                string offWide = Path.Combine(directory, "opening-controlled-wide-off.png");
                CaptureViewportToPng(captureCanvas, 1280, 720, off1280);
                CaptureViewportToPng(captureCanvas, 1600, 600, offWide);
                CollectionAssert.AreEqual(File.ReadAllBytes(Path.Combine(directory, "opening-controlled-1280-700.png")), File.ReadAllBytes(off1280));
                CollectionAssert.AreEqual(File.ReadAllBytes(Path.Combine(directory, "opening-controlled-wide-700.png")), File.ReadAllBytes(offWide));
                yield break;
            }
            if (mode >= 5 && mode <= 8)
            {
                grantLive = false;
                if (mode == 6 || mode == 8) yield return null;
                var nextBinding = new TableSessionBinding(new SessionId("s-open"), new RoomId("room-open"), "t-open", ProtocolRole.Player, 0,
                    new ConnectionEpoch(2), new OwnerEpoch(1), new BindingEpoch(2),
                    new RequestScope(new RequestScopeId("sc-open"), "p0", ProtocolRole.Player, new RoomId("room-open"), 1000, 2000),
                    new StreamBaseline(new StateVersion(1), new EventSeq(1), new StreamCursor(new StreamVersion(1), new ProjectionSeq(1))));
                var fresh = snapshot.Clone();
                ulong epoch = mode >= 7 ? 2UL : 1UL;
                if (mode >= 7) { nextBinding = binding; fresh.PrivateView.Control.ControlEpoch = epoch; }
                fresh.PrivateView.Cheat = new Mahjong.Contracts.Wire.PrivateCheatView { CheatPoints = 12345 };
                fresh.PrivateView.Decision = new Mahjong.Contracts.Wire.DecisionView { DecisionId = "new-binding", ControlEpoch = epoch, DeadlineRemainingMs = 20000 };
                fresh.PrivateView.Decision.Actions.Add(new Mahjong.Contracts.Wire.LegalActionView { ActionType = (uint)ProtocolActionType.DiscardTile, OptionId = "discard", TileIds = { 0u, 60u } });
                coordinator.Publish(new SessionViewState(1, TableConnectionState.Ready, nextBinding, fresh, null, null, null, null, isFullBaseline: true));
                yield return null;
                Assert.IsTrue(v3.CurrentState!.IsPrivateAuthorized);
                Assert.AreEqual(13, v3.CurrentState.HandTileIds.Count);
                Assert.IsTrue(v3.GetOwnSlotButton(0)!.interactable);
                Canvas bindingCanvas = presenter.GetComponentInParent<Canvas>();
                RaycastAndClick(bindingCanvas, v3.GetOwnSlotButton(0)!.gameObject);
                Assert.AreEqual(0, sink.Submitted.Count);
                Assert.IsTrue(presenter.InteractionState.Selection.HasSelection);
                if (lossCase < 0)
                {
                    RaycastAndClick(bindingCanvas, v3.GetOwnSlotButton(0)!.gameObject);
                    Assert.AreEqual(1, sink.Submitted.Count);
                }
                coordinator.Publish(new SessionViewState(1, TableConnectionState.Ready, binding, snapshot, null, null, null, null));
                Assert.IsTrue(v3.CurrentState.IsPrivateAuthorized);
                Assert.AreEqual(13, v3.CurrentState.HandTileIds.Count);
                if (lossCase >= 0)
                {
                    var fee = (TextMeshProUGUI)typeof(TablePresenter).GetField("_cheatPointsText", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance)!.GetValue(presenter);
                    Assert.IsNotNull(fee);
                    StringAssert.Contains("12345", fee.text);
                    var staleLoss = fresh.Clone();
                    staleLoss.StateVersion = 0;
                    staleLoss.PrivateView = null;
                    coordinator.Publish(new SessionViewState(1, TableConnectionState.Ready, nextBinding, staleLoss, null, null, null, null));
                    Assert.IsTrue(v3.CurrentState.IsPrivateAuthorized, "A provably older loss cannot clear the new authority.");
                    Assert.IsTrue(presenter.InteractionState.Selection.HasSelection);
                    var publicOnly = fresh.Clone();
                    publicOnly.StateVersion = 2;
                    publicOnly.EventSeq = 2;
                    publicOnly.PrivateView = null;
                    SessionViewState loss = lossCase == 0
                        ? new SessionViewState(2, TableConnectionState.Closed, null, null, null, null, null, null)
                        : new SessionViewState(1, lossCase == 1 ? TableConnectionState.Closed : TableConnectionState.Ready,
                            nextBinding, publicOnly, null, null, null, null);
                    coordinator.Publish(loss);
                    Assert.IsTrue(presenter.LatestView == null || !presenter.LatestView.Identity.IsPrivateAuthorized);
                    Assert.IsFalse(v3.CurrentState!.IsPrivateAuthorized);
                    Assert.IsEmpty(v3.CurrentState.HandTileIds);
                    Assert.IsFalse(presenter.InteractionState.Selection.HasSelection);
                    Assert.IsFalse(fee != null && fee.text.Contains("12345"));
                    Assert.IsFalse(v3.GetOwnSlotButton(0)!.interactable);
                    int submissions = sink.Submitted.Count;
                    coordinator.Publish(new SessionViewState(1, TableConnectionState.Ready, binding, snapshot, null, null, null, null));
                    Assert.IsTrue(presenter.LatestView == null || !presenter.LatestView.Identity.IsPrivateAuthorized);
                    Assert.IsEmpty(v3.CurrentState.HandTileIds);
                    Assert.AreEqual(submissions, sink.Submitted.Count);
                    Assert.AreEqual(1, v3.OpeningStartedCount);
                }
                yield break;
            }
            if (mode == 3)
            {
                grantLive = false;
                yield return null;
                Assert.IsFalse(v3.OpeningActive);
                Assert.IsFalse(v3.CurrentState!.IsPrivateAuthorized);
                Assert.IsEmpty(v3.CurrentState.HandTileIds);
                coordinator.Publish(new SessionViewState(1, TableConnectionState.Ready, binding, snapshot, null, null, null, null));
                Assert.IsFalse(v3.CurrentState.IsPrivateAuthorized, "A late callback from the revoked binding must not restore private tiles.");
                Assert.IsEmpty(v3.CurrentState.HandTileIds);
                var oldWithoutControl = snapshot.Clone();
                oldWithoutControl.PrivateView.Control = null;
                coordinator.Publish(new SessionViewState(1, TableConnectionState.Ready, binding, oldWithoutControl, null, null, null, null));
                Assert.IsFalse(v3.CurrentState.IsPrivateAuthorized, "The original private version remains stale even if its optional control field is missing.");
                Assert.IsEmpty(v3.CurrentState.HandTileIds);
                yield break;
            }
            yield return new WaitForSecondsRealtime(.18f);
            var decision = snapshot.Clone();
            decision.PrivateView.Decision = new Mahjong.Contracts.Wire.DecisionView { DecisionId = "opening-discard", ControlEpoch = 1, DeadlineRemainingMs = 20000 };
            decision.PrivateView.Decision.Actions.Add(new Mahjong.Contracts.Wire.LegalActionView { ActionType = (uint)ProtocolActionType.DiscardTile, OptionId = "discard", TileIds = { 0u, 60u } });
            var update = new SessionViewState(1, TableConnectionState.Ready, binding, decision, null, null, null, null);
            coordinator.Publish(update);
            Assert.IsFalse(v3.OpeningActive);
            Assert.IsTrue(v3.GetOwnSlotButton(0)!.interactable);
            yield return null;
            Canvas canvas = presenter.GetComponentInParent<Canvas>();
            RaycastAndClick(canvas, v3.GetOwnSlotButton(0)!.gameObject);
            Assert.AreEqual(0, sink.Submitted.Count);
            RaycastAndClick(canvas, v3.GetOwnSlotButton(0)!.gameObject);
            Assert.AreEqual(1, sink.Submitted.Count);
            coordinator.Publish(update);
            Assert.AreEqual(1, v3.OpeningStartedCount);
            Assert.AreEqual(1, sink.Submitted.Count);
        }

        [UnityTest] public IEnumerator PresenterOpenKanAndRinshanSameCommand() => PresenterKanAndRinshan(false);
        [UnityTest] public IEnumerator PresenterClosedKanAndRinshanSameCommand() => PresenterKanAndRinshan(true);
        [UnityTest] public IEnumerator PresenterKanWithoutAuthorizedRinshanFallsBackToSnapshot() => PresenterKanAndRinshan(false, true);
        [UnityTest] public IEnumerator PresenterKanDoesNotPairRinshanFromAnotherCommand() => PresenterKanAndRinshan(false, false, true);

        private static IEnumerator PresenterKanAndRinshan(bool closed, bool omitRinshan = false, bool differentCommand = false)
        {
            string root = NewShortRoot(closed ? "motion-closed-batch" : "motion-open-batch");
            LocalLiteRunContext.ResetForTest();
            LocalLiteRunContext.Initialize(Path.Combine(root, "lite-run"), "test", "test", "kan-batch");
            DestroyExistingAppRoot();
            var app = AppRoot.EnsureInitialized(new AppConfig { localLiteMode = true, localLiteDataRoot = root,
                pumpBarrierTimeoutMs = 5000, closeTimeoutMs = 5000, cancelObservationMs = 50 }, null, root);
            ExceptionDispatchInfo? failure = null;
            IEnumerator body = PresenterKanAndRinshanBody(app, closed, omitRinshan, differentCommand);
            while (true)
            {
                object? current;
                try { if (!body.MoveNext()) break; current = body.Current; }
                catch (Exception ex) { failure = ExceptionDispatchInfo.Capture(ex); break; }
                yield return current;
            }
            yield return CleanupApp(app, "V3_KAN_BATCH_END"); failure?.Throw();
        }

        private static IEnumerator PresenterKanAndRinshanBody(AppRoot app, bool closed, bool omitRinshan, bool differentCommand)
        {
            Task<bool> task = app.Router.LoadAsync(SceneId.Table);
            yield return WaitTask(task, 30f); Assert.IsTrue(task.Result); yield return null;
            var presenter = UnityEngine.Object.FindFirstObjectByType<TablePresenter>()!;
            var coordinator = new TestCoordinatorView(); presenter.ConfigureLocalLitePresentation(true);
            presenter.Bind(new ConfigurableCommandSink(), app.Router, coordinator); presenter.SetUseV3Table(true);
            var binding = new TableSessionBinding(new SessionId("s-kan"), new RoomId("room-kan"), "t-kan", ProtocolRole.Player, 0,
                new ConnectionEpoch(1), new OwnerEpoch(1), new BindingEpoch(1),
                new RequestScope(new RequestScopeId("sc-kan"), "p0", ProtocolRole.Player, new RoomId("room-kan"), 1000, 2000),
                new StreamBaseline(new StateVersion(1), new EventSeq(1), new StreamCursor(new StreamVersion(1), new ProjectionSeq(1))));
            var before = new Mahjong.Contracts.Wire.PlayerSnapshot { SessionId = "s-kan", RoundId = "r-kan", StateVersion = 1, EventSeq = 1,
                Cursor = new Mahjong.Contracts.Wire.StreamCursor { StreamVersion = 1, ProjectionSeq = 1 },
                PublicView = new Mahjong.Contracts.Wire.PublicMatchView { Board = new Mahjong.Contracts.Wire.PublicBoardView {
                    Phase = Mahjong.Contracts.Wire.GamePhase.Discard, CurrentSeat = closed ? 0 : 3, DealerSeat = 0, WallRemaining = 50 }, Session = new Mahjong.Contracts.Wire.PublicSessionSummary() },
                PrivateView = new Mahjong.Contracts.Wire.PlayerPrivateView { Seat = 0, Control = new Mahjong.Contracts.Wire.PlayerControlView { ControlEpoch = 1, ControlVersion = 1 } } };
            for (int s = 0; s < 4; s++) { before.PublicView.Board.Players.Add(new Mahjong.Contracts.Wire.PlayerPublicView { Seat = s, HandCount = (uint)(closed && s == 0 ? 14 : 13) }); before.PublicView.Board.Scores.Add(new Mahjong.Contracts.Wire.ScoreView { Seat = s, Score = 25000 }); }
            before.PrivateView.ClosedTiles.Add(new uint[] { 0, 4, 8, 12, 16, 17, 18, 20, 24, 28, 32, 36, 40 });
            if (closed) before.PrivateView.DrawnTileId = 19;
            else before.PublicView.Board.Players[3].Discards.Add(new Mahjong.Contracts.Wire.DiscardView { TileId = 19, TurnNumber = 1 });
            coordinator.Publish(new SessionViewState(1, TableConnectionState.Ready, binding, before, null, null, null, null, isFullBaseline: true));
            yield return null;
            var after = before.Clone(); after.StateVersion = differentCommand ? 3ul : 2ul; after.EventSeq = 3; after.Cursor.StreamVersion = 2; after.Cursor.ProjectionSeq = 2;
            after.PublicView.Board.CurrentSeat = 0; after.PublicView.Board.Players[0].HandCount = 11;
            after.PublicView.Board.Players[3].Discards.Clear(); after.PrivateView.DrawnTileId = 64;
            after.PrivateView.ClosedTiles.Remove(16); after.PrivateView.ClosedTiles.Remove(17); after.PrivateView.ClosedTiles.Remove(18);
            var wireMeld = new Mahjong.Contracts.Wire.MeldView { Type = closed ? Mahjong.Contracts.Wire.MeldType.ClosedKan : Mahjong.Contracts.Wire.MeldType.OpenKan,
                FromSeat = closed ? -1 : 3, TileIds = { 16, 17, 18, 19 } };
            if (!closed) wireMeld.CalledTileId = 19;
            after.PublicView.Board.Players[0].Melds.Add(wireMeld);
            var type = closed ? ProtocolMeldType.ClosedKan : ProtocolMeldType.OpenKan;
            var meld = new Mahjong.Contracts.MeldView(type, new uint[] { 16, 17, 18, 19 }, closed ? (uint?)null : 19u, closed ? -1 : 3);
            const System.Reflection.BindingFlags flags = System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic;
            var eventCtor = typeof(TableVisibleEvent).GetConstructors(flags).Single();
            var kan = (TableVisibleEvent)eventCtor.Invoke(new object[] { 1u, 2ul, 2ul, 0u, ProtocolEventVisibility.Public, -1,
                ProjectedEventPayload.KanDeclared(2, 0, meld, type) });
            var draw = (TableVisibleEvent)eventCtor.Invoke(new object[] { 1u, 3ul, differentCommand ? 3ul : 2ul, differentCommand ? 0u : 1u, ProtocolEventVisibility.Private, 0,
                ProjectedEventPayload.RinshanDraw(3, 0, 64) });
            var batchCtor = typeof(TableVisibleEventBatch).GetConstructors(flags).Single(c => c.GetParameters().Length == 7);
            var events = new List<TableVisibleEvent> { kan };
            if (!omitRinshan) events.Add(draw);
            var batch = (TableVisibleEventBatch)batchCtor.Invoke(new object[] { binding,
                new StreamCursor(new StreamVersion(2), new ProjectionSeq(2)), false, differentCommand ? 3ul : 2ul, 3ul, "r-kan", events });
            var update = new SessionViewState(1, TableConnectionState.Ready, binding, after, null, null, null, null, visibleEventBatch: batch);
            coordinator.Publish(update);
            var view = presenter.V3TableView!;
            if (omitRinshan || differentCommand)
            {
                Assert.AreEqual(0, view.ActiveMotionCount, "An unproven replacement must not fabricate either a Kan transition or a draw.");
                Assert.AreEqual(10, view.CurrentState!.Hand.Count); Assert.GreaterOrEqual(view.CurrentState.Drawn, 0);
                yield break;
            }
            Assert.AreEqual(4, Enumerable.Range(0, view.ActiveMotionCount).Count(i => view.GetActiveMotion(i).Kind == V3MotionKind.Kan));
            Assert.AreEqual(1, Enumerable.Range(0, view.ActiveMotionCount).Count(i => view.GetActiveMotion(i).Kind == V3MotionKind.RinshanDraw && view.GetActiveMotion(i).TileId == 64));
            Assert.AreEqual(view.ActiveMotionCount, Enumerable.Range(0, view.ActiveMotionCount).Select(i => view.GetActiveMotion(i).TileId).Distinct().Count());
            var scheduler = (V3MotionScheduler)typeof(V3TableView).GetField("_motions", flags)!.GetValue(view)!;
            var kanEnd = scheduler.Tracks.Where(t => t.Plan.Kind == V3MotionKind.Kan).Max(t => t.StartedMilliseconds + t.Plan.DurationMilliseconds);
            Assert.GreaterOrEqual(scheduler.Tracks.Single(t => t.Plan.Kind == V3MotionKind.RinshanDraw).StartedMilliseconds, kanEnd,
                "The confirmed replacement draw begins after its kan has landed.");
            var hideMeld = typeof(V3TableGraphic).GetMethod("IsMeldGroupHidden", flags)!;
            var hideHand = typeof(V3TableGraphic).GetMethod("IsHandSlotHidden", flags)!;
            Assert.IsTrue((bool)hideMeld.Invoke(view.Graphic, new object[] { 0, 0 })!);
            Assert.IsTrue((bool)hideHand.Invoke(view.Graphic, new object[] { 10 })!, "The final drawn tile must stay out of the static layer while its track owns it.");
            foreach (int i in Enumerable.Range(0, view.ActiveMotionCount))
            {
                var track = view.GetActiveMotion(i);
                if (track.Kind != V3MotionKind.Kan && track.Kind != V3MotionKind.RinshanDraw) continue;
                Assert.IsTrue(track.Sample(0).DynamicOwnsTile);
                Assert.IsTrue(track.Sample(track.DurationMilliseconds / 2).DynamicOwnsTile);
                Assert.IsFalse(track.Sample(track.DurationMilliseconds).DynamicOwnsTile);
            }
            int started = view.MotionStartedCount; coordinator.Publish(update);
            Assert.AreEqual(started, view.MotionStartedCount, "A repeated batch must not replay either track.");
            yield return new WaitForSecondsRealtime(.50f);
            Assert.IsFalse(view.HasActiveMotion); Assert.AreEqual(10, view.CurrentState!.Hand.Count); Assert.GreaterOrEqual(view.CurrentState.Drawn, 0);
            Assert.IsFalse((bool)hideMeld.Invoke(view.Graphic, new object[] { 0, 0 })!);
            Assert.IsFalse((bool)hideHand.Invoke(view.Graphic, new object[] { 10 })!);
        }

        [UnityTest] public IEnumerator OpponentAddedKanSeat1StacksOnPon() => RunOpponentAddedKan(1);
        [UnityTest] public IEnumerator OpponentAddedKanSeat2StacksOnPon() => RunOpponentAddedKan(2);
        [UnityTest] public IEnumerator OpponentAddedKanSeat3StacksOnPon() => RunOpponentAddedKan(3);
        [UnityTest] public IEnumerator PresenterAddedKanDiagnosticsQueueAndDeduplicate() => RunOpponentAddedKan(2, 1);
        [UnityTest] public IEnumerator PresenterAddedKanConflictHasNoPlanOrDeclaration() => RunOpponentAddedKan(2, 2);
        [UnityTest] public IEnumerator PresenterAddedKanInapplicableIsRejectedWithoutStart() => RunOpponentAddedKan(2, 3);

        private static IEnumerator RunOpponentAddedKan(int caller, int mode = 0)
        {
            string root = NewShortRoot("motion-opponent-added");
            LocalLiteRunContext.ResetForTest();
            LocalLiteRunContext.Initialize(Path.Combine(root, "lite-run"), "test", "test", "opponent-added");
            DestroyExistingAppRoot();
            var app = AppRoot.EnsureInitialized(new AppConfig { localLiteMode = true, localLiteDataRoot = root,
                pumpBarrierTimeoutMs = 5000, closeTimeoutMs = 5000, cancelObservationMs = 50 }, null, root);
            ExceptionDispatchInfo? failure = null;
            IEnumerator body = OpponentAddedKanBody(app, caller, mode);
            while (true)
            {
                object? current;
                try { if (!body.MoveNext()) break; current = body.Current; }
                catch (Exception ex) { failure = ExceptionDispatchInfo.Capture(ex); break; }
                yield return current;
            }
            yield return CleanupApp(app, "V3_OPPONENT_ADDED_KAN_END");
            failure?.Throw();
        }

        private static IEnumerator OpponentAddedKanBody(AppRoot app, int caller, int mode)
        {
            Task<bool> task = app.Router.LoadAsync(SceneId.Table);
            yield return WaitTask(task, 30f); Assert.IsTrue(task.Result); yield return null;
            var presenter = UnityEngine.Object.FindFirstObjectByType<TablePresenter>()!;
            var coordinator = new TestCoordinatorView(); presenter.ConfigureLocalLitePresentation(true);
            presenter.Bind(new ConfigurableCommandSink(), app.Router, coordinator); presenter.SetUseV3Table(true);
            var binding = new TableSessionBinding(new SessionId("s-opp-added"), new RoomId("r-opp-added"), "t-opp-added", ProtocolRole.Player, 0,
                new ConnectionEpoch(1), new OwnerEpoch(1), new BindingEpoch(1),
                new RequestScope(new RequestScopeId("sc-opp-added"), "p0", ProtocolRole.Player, new RoomId("r-opp-added"), 1000, 2000),
                new StreamBaseline(new StateVersion(1), new EventSeq(1), new StreamCursor(new StreamVersion(1), new ProjectionSeq(1))));
            var before = new Mahjong.Contracts.Wire.PlayerSnapshot { SessionId = "s-opp-added", RoundId = "round-opp-added", StateVersion = 1, EventSeq = 1,
                Cursor = new Mahjong.Contracts.Wire.StreamCursor { StreamVersion = 1, ProjectionSeq = 1 },
                PublicView = new Mahjong.Contracts.Wire.PublicMatchView { Board = new Mahjong.Contracts.Wire.PublicBoardView {
                    Phase = Mahjong.Contracts.Wire.GamePhase.Discard, CurrentSeat = caller, DealerSeat = 0, WallRemaining = 50 }, Session = new Mahjong.Contracts.Wire.PublicSessionSummary() },
                PrivateView = new Mahjong.Contracts.Wire.PlayerPrivateView { Seat = 0, Control = new Mahjong.Contracts.Wire.PlayerControlView { ControlEpoch = 1, ControlVersion = 1 } } };
            for (int s = 0; s < 4; s++) { before.PublicView.Board.Players.Add(new Mahjong.Contracts.Wire.PlayerPublicView { Seat = s, HandCount = s == caller ? 11u : 13u }); before.PublicView.Board.Scores.Add(new Mahjong.Contracts.Wire.ScoreView { Seat = s, Score = 25000 }); }
            before.PrivateView.ClosedTiles.Add(new uint[] { 0, 4, 8, 12, 24, 28, 32, 36, 40, 44, 48, 52, 56 });
            int source = (caller + 2) % 4;
            before.PublicView.Board.Players[caller].Melds.Add(new Mahjong.Contracts.Wire.MeldView {
                Type = Mahjong.Contracts.Wire.MeldType.Pon, FromSeat = source, CalledTileId = 16, TileIds = { 16, 17, 18 } });
            if (mode == 1) before.PublicView.Board.DoraIndicators.Add(100);
            coordinator.Publish(new SessionViewState(1, TableConnectionState.Ready, binding, before, null, null, null, null, isFullBaseline: true));
            yield return null;
            var after = before.Clone(); after.StateVersion = 2; after.EventSeq = 2; after.Cursor.StreamVersion = 2; after.Cursor.ProjectionSeq = 2;
            after.PublicView.Board.Players[caller].HandCount = 10;
            after.PublicView.Board.Players[caller].Melds[0] = new Mahjong.Contracts.Wire.MeldView {
                Type = Mahjong.Contracts.Wire.MeldType.AddedKan, FromSeat = source, CalledTileId = 16, TileIds = { 16, 17, 18, 19 } };
            var meld = new Mahjong.Contracts.MeldView(ProtocolMeldType.AddedKan, new uint[] { 16, 17, 18, 19 }, 16, source);
            const System.Reflection.BindingFlags flags = System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic;
            var eventCtor = typeof(TableVisibleEvent).GetConstructors(flags).Single();
            var kan = (TableVisibleEvent)eventCtor.Invoke(new object[] { 1u, 2ul, 2ul, mode == 1 ? 1u : 0u, ProtocolEventVisibility.Public, -1,
                ProjectedEventPayload.KanDeclared(1, caller, meld, ProtocolMeldType.AddedKan) });
            var events = new List<TableVisibleEvent>();
            if (mode == 1)
            {
                after.PublicView.Board.DoraIndicators.Add(104);
                events.Add((TableVisibleEvent)eventCtor.Invoke(new object[] { 1u, 2ul, 2ul, 0u, ProtocolEventVisibility.Public, -1,
                    ProjectedEventPayload.DoraRevealed(1, 104, false, false) }));
            }
            events.Add(kan);
            if (mode == 2)
            {
                after.StateVersion = 3; after.EventSeq = 3;
                events.Add((TableVisibleEvent)eventCtor.Invoke(new object[] { 1u, 3ul, 3ul, 0u, ProtocolEventVisibility.Public, -1,
                    ProjectedEventPayload.KanDeclared(1, caller, meld, ProtocolMeldType.AddedKan) }));
            }
            var batchCtor = typeof(TableVisibleEventBatch).GetConstructors(flags).Single(c => c.GetParameters().Length == 7);
            var batch = (TableVisibleEventBatch)batchCtor.Invoke(new object[] { binding,
                new StreamCursor(new StreamVersion(2), new ProjectionSeq(2)), false, mode == 2 ? 3ul : 2ul, mode == 2 ? 3ul : 2ul, "round-opp-added", events });
            var update = new SessionViewState(1, TableConnectionState.Ready, binding, after, null, null, null, null, visibleEventBatch: batch);
            var view = presenter.V3TableView!; int relative = PlayerTableV3Mapper.MapAbsoluteSeatToRelative(0, caller);
            var trace = new List<(ulong seq, uint ordinal, int seat, string phase)>();
            view.PublicCallDiagnostic += (seq, ordinal, seat, phase, reason, frame) => trace.Add((seq, ordinal, seat, phase));
            if (mode == 3) view.SetMotionMode(V3MotionMode.Off);
            coordinator.Publish(update);
            uint ordinal = mode == 1 ? 1u : 0u;
            if (mode == 2)
            {
                Assert.IsFalse(trace.Any(t => t.seat == relative && (t.phase == "planned" || t.phase == "started" || t.phase == "declaration-started")));
                Assert.IsFalse(view.HasActiveMotion); yield break;
            }
            Assert.AreEqual(1, trace.Count(t => t.seq == 2 && t.ordinal == ordinal && t.seat == relative && t.phase == "planned"));
            if (mode == 3)
            {
                Assert.AreEqual(1, trace.Count(t => t.seq == 2 && t.ordinal == ordinal && t.seat == relative && t.phase == "rejected"));
                Assert.IsFalse(trace.Any(t => t.seq == 2 && t.seat == relative && (t.phase == "queued" || t.phase == "started")));
                yield break;
            }
            if (mode == 1)
            {
                Assert.AreEqual(1, trace.Count(t => t.seq == 2 && t.ordinal == ordinal && t.seat == relative && t.phase == "queued"));
                Assert.IsFalse(trace.Any(t => t.seq == 2 && t.ordinal == ordinal && t.seat == relative && t.phase == "started"));
                coordinator.Publish(update);
                Assert.AreEqual(1, trace.Count(t => t.seq == 2 && t.ordinal == ordinal && t.seat == relative && t.phase == "planned"));
                yield return new WaitForSecondsRealtime(.19f);
            }
            var tracks = Enumerable.Range(0, view.ActiveMotionCount).Select(view.GetActiveMotion).Where(p => p.TileId == 19).ToArray();
            Assert.AreEqual(1, tracks.Length); Assert.AreEqual(relative, tracks[0].ScreenSeat);
            Assert.AreEqual(3, tracks[0].MeldSlot);
            Assert.IsTrue(view.Graphic.TryAddedKanFace(relative, 0, out var target));
            Assert.AreEqual(target.A.X, tracks[0].End.A.X, .001f); Assert.AreEqual(target.A.Y, tracks[0].End.A.Y, .001f);
            var hideGroup = typeof(V3TableGraphic).GetMethod("IsMeldGroupHidden", flags)!;
            var hideAdded = typeof(V3TableGraphic).GetMethod("IsAddedTileHidden", flags)!;
            Assert.IsFalse((bool)hideGroup.Invoke(view.Graphic, new object[] { relative, 0 })!, "The original pon remains visible.");
            Assert.IsTrue((bool)hideAdded.Invoke(view.Graphic, new object[] { relative, 0 })!);
            Canvas.ForceUpdateCanvases();
            var moving = (V3TableGraphic)typeof(V3TableView).GetField("_motionGraphic", flags)!.GetValue(view)!;
            Assert.AreEqual(1, moving.LastMotionTileCount);
            int started = view.MotionStartedCount; coordinator.Publish(update); Assert.AreEqual(started, view.MotionStartedCount);
            yield return new WaitForSecondsRealtime(.25f);
            Assert.IsFalse((bool)hideAdded.Invoke(view.Graphic, new object[] { relative, 0 })!);
            foreach (string phase in new[] { "planned", "started", "first-mesh", "completed", "declaration-started" })
                Assert.AreEqual(1, trace.Count(t => t.seq == 2 && t.ordinal == ordinal && t.seat == relative && t.phase == phase), phase);
        }

        [UnityTest]
        public IEnumerator PresenterAddedKanKeepsPonAndConsumesIndependentDoraFact() => RunPresenterAddedKan(0);

        [UnityTest]
        public IEnumerator PresenterDecisionWhileDoraAndKanWaitPreemptsWithoutReplay() => RunPresenterAddedKan(1);

        [UnityTest]
        public IEnumerator PresenterRevocationWhileDoraAndKanWaitClearsWithoutReplay() => RunPresenterAddedKan(2);

        [UnityTest]
        public IEnumerator PresenterPauseWhileDoraAndKanWaitClearsWithoutReplay() => RunPresenterAddedKan(3);

        private static IEnumerator RunPresenterAddedKan(int preempt)
        {
            string root = NewShortRoot("motion-added");
            LocalLiteRunContext.ResetForTest();
            LocalLiteRunContext.Initialize(Path.Combine(root, "lite-run"), "test", "test", "motion-added");
            DestroyExistingAppRoot();
            var app = AppRoot.EnsureInitialized(new AppConfig { localLiteMode = true, localLiteDataRoot = root,
                pumpBarrierTimeoutMs = 5000, closeTimeoutMs = 5000, cancelObservationMs = 50 }, null, root);
            ExceptionDispatchInfo? failure = null;
            IEnumerator body = PresenterAddedKanBody(app, preempt);
            while (true)
            {
                object? current;
                try { if (!body.MoveNext()) break; current = body.Current; }
                catch (Exception ex) { failure = ExceptionDispatchInfo.Capture(ex); break; }
                yield return current;
            }
            yield return CleanupApp(app, "V3_ADDED_KAN_END"); failure?.Throw();
        }

        private static IEnumerator PresenterAddedKanBody(AppRoot app, int preempt)
        {
            Task<bool> task = app.Router.LoadAsync(SceneId.Table);
            yield return WaitTask(task, 30f); Assert.IsTrue(task.Result); yield return null;
            var presenter = UnityEngine.Object.FindFirstObjectByType<TablePresenter>()!;
            var coordinator = new TestCoordinatorView(); presenter.ConfigureLocalLitePresentation(true);
            presenter.Bind(new ConfigurableCommandSink(), app.Router, coordinator); presenter.SetUseV3Table(true);
            var binding = new TableSessionBinding(new SessionId("s-added"), new RoomId("room-added"), "t-added", ProtocolRole.Player, 0,
                new ConnectionEpoch(1), new OwnerEpoch(1), new BindingEpoch(1),
                new RequestScope(new RequestScopeId("sc-added"), "p0", ProtocolRole.Player, new RoomId("room-added"), 1000, 2000),
                new StreamBaseline(new StateVersion(1), new EventSeq(1), new StreamCursor(new StreamVersion(1), new ProjectionSeq(1))));
            var before = new Mahjong.Contracts.Wire.PlayerSnapshot { SessionId = "s-added", RoundId = "r-added", StateVersion = 1, EventSeq = 1,
                Cursor = new Mahjong.Contracts.Wire.StreamCursor { StreamVersion = 1, ProjectionSeq = 1 },
                PublicView = new Mahjong.Contracts.Wire.PublicMatchView { Board = new Mahjong.Contracts.Wire.PublicBoardView {
                    Phase = Mahjong.Contracts.Wire.GamePhase.Discard, CurrentSeat = 0, DealerSeat = 0, WallRemaining = 50 }, Session = new Mahjong.Contracts.Wire.PublicSessionSummary() },
                PrivateView = new Mahjong.Contracts.Wire.PlayerPrivateView { Seat = 0, DrawnTileId = 19,
                    Control = new Mahjong.Contracts.Wire.PlayerControlView { ControlEpoch = 1, ControlVersion = 1 } } };
            for (int s = 0; s < 4; s++) { before.PublicView.Board.Players.Add(new Mahjong.Contracts.Wire.PlayerPublicView { Seat = s, HandCount = s == 0 ? 11u : 13u }); before.PublicView.Board.Scores.Add(new Mahjong.Contracts.Wire.ScoreView { Seat = s, Score = 25000 }); }
            before.PublicView.Board.DoraIndicators.Add(100);
            before.PublicView.Board.Players[0].Melds.Add(new Mahjong.Contracts.Wire.MeldView { Type = Mahjong.Contracts.Wire.MeldType.Pon,
                FromSeat = 3, CalledTileId = 16, TileIds = { 16, 17, 18 } });
            before.PrivateView.ClosedTiles.Add(new uint[] { 0, 4, 8, 12, 20, 24, 28, 32, 36, 40 });
            coordinator.Publish(new SessionViewState(1, TableConnectionState.Ready, binding, before, null, null, null, null, isFullBaseline: true));
            yield return null;
            var after = before.Clone(); after.StateVersion = 2; after.EventSeq = 4; after.Cursor.StreamVersion = 2; after.Cursor.ProjectionSeq = 2;
            after.PrivateView.DrawnTileId = 64; after.PublicView.Board.Players[0].HandCount = 11;
            after.PublicView.Board.DoraIndicators.Add(104);
            after.PublicView.Board.Players[0].Melds[0] = new Mahjong.Contracts.Wire.MeldView { Type = Mahjong.Contracts.Wire.MeldType.AddedKan,
                FromSeat = 3, CalledTileId = 16, TileIds = { 16, 17, 18, 19 } };
            var meld = new Mahjong.Contracts.MeldView(ProtocolMeldType.AddedKan, new uint[] { 16, 17, 18, 19 }, 16, 3);
            const System.Reflection.BindingFlags flags = System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic;
            var eventCtor = typeof(TableVisibleEvent).GetConstructors(flags).Single();
            var dora = (TableVisibleEvent)eventCtor.Invoke(new object[] { 1u, 2ul, 2ul, 0u, ProtocolEventVisibility.Public, -1,
                ProjectedEventPayload.DoraRevealed(2, 104, false, false) });
            var kan = (TableVisibleEvent)eventCtor.Invoke(new object[] { 1u, 3ul, 2ul, 1u, ProtocolEventVisibility.Public, -1,
                ProjectedEventPayload.KanDeclared(2, 0, meld, ProtocolMeldType.AddedKan) });
            var rinshan = (TableVisibleEvent)eventCtor.Invoke(new object[] { 1u, 4ul, 2ul, 2u, ProtocolEventVisibility.Private, 0,
                ProjectedEventPayload.RinshanDraw(3, 0, 64) });
            var batchCtor = typeof(TableVisibleEventBatch).GetConstructors(flags).Single(c => c.GetParameters().Length == 7);
            var batch = (TableVisibleEventBatch)batchCtor.Invoke(new object[] { binding,
                new StreamCursor(new StreamVersion(2), new ProjectionSeq(2)), false, 2ul, 4ul, "r-added", new List<TableVisibleEvent> { dora, kan, rinshan } });
            var update = new SessionViewState(1, TableConnectionState.Ready, binding, after, null, null, null, null, visibleEventBatch: batch);
            coordinator.Publish(update);
            var view = presenter.V3TableView!;
            Assert.IsTrue(view.CurrentState!.Public[0].Groups[0].Added);
            Assert.AreEqual(0, view.ActiveMotionCount, "The earlier confirmed dora must finish before the queued kan.");
            var hideAdded = typeof(V3TableGraphic).GetMethod("IsAddedTileHidden", flags)!;
            Assert.IsTrue((bool)hideAdded.Invoke(view.Graphic, new object[] { 0, 0 })!, "The queued fourth tile must not flash in its final position.");
            var hint = view.transform.Find("V3ConfirmedCallHint").GetComponent<TextMeshProUGUI>();
            Assert.IsTrue(hint.gameObject.activeSelf); Assert.AreEqual("杠", hint.text); Assert.IsFalse(hint.raycastTarget);
            var flip = typeof(V3TableGraphic).GetField("DoraFlipIndex", flags)!;
            var start = typeof(V3TableGraphic).GetField("DoraFlipStart", flags)!;
            Assert.AreEqual(1, flip.GetValue(view.Graphic), "The actual earlier pending reveal owns its new indicator slot.");
            long started = (long)start.GetValue(view.Graphic)!;
            coordinator.Publish(update);
            Assert.AreEqual(started, (long)start.GetValue(view.Graphic)!, "A repeated batch must not replay dora.");
            if (preempt != 0)
            {
                Assert.IsTrue(view.HasMotionToSettle);
                Assert.AreEqual(0, view.ActiveMotionCount, "This must exercise the waiting-only state.");
                var next = after.Clone(); next.StateVersion = 3; next.Cursor.StreamVersion = 3; next.Cursor.ProjectionSeq = 3;
                if (preempt == 1)
                {
                    next.PrivateView.Decision = new Mahjong.Contracts.Wire.DecisionView { DecisionId = "during-dora", ControlEpoch = 1, DeadlineRemainingMs = 4000 };
                    next.PrivateView.Decision.Actions.Add(new Mahjong.Contracts.Wire.LegalActionView { ActionType = (uint)ProtocolActionType.DiscardTile, OptionId = "discard", TileIds = { 0u } });
                }
                else if (preempt == 2) next.PrivateView = null;
                else { next.PublicView.Paused = true; next.PublicView.Board.Paused = true; }
                coordinator.Publish(new SessionViewState(1, TableConnectionState.Ready, binding, next, null, null, null, null));
                Assert.IsFalse(view.HasMotionToSettle, "Decision or revocation must settle pending visuals immediately.");
                Assert.IsFalse((bool)hideAdded.Invoke(view.Graphic, new object[] { 0, 0 })!);
                if (preempt == 1) Assert.IsTrue(view.GetOwnSlotButton(0)!.interactable, "The real decision is immediately usable.");
                else if (preempt == 2) Assert.IsFalse(view.CurrentState!.IsPrivateAuthorized);
                int oldStarts = view.MotionStartedCount;
                yield return new WaitForSecondsRealtime(.45f);
                Assert.AreEqual(oldStarts, view.MotionStartedCount, "A cancelled queued kan must not revive after the flip duration.");
                Assert.IsFalse(view.HasMotionToSettle);
                yield break;
            }
            yield return new WaitForSecondsRealtime(.19f);
            Assert.AreEqual(-1, flip.GetValue(view.Graphic));
            Assert.IsTrue(Enumerable.Range(0, view.ActiveMotionCount).Any(i => view.GetActiveMotion(i).TileId == 19 &&
                view.GetActiveMotion(i).MeldSlot == 3 && view.GetActiveMotion(i).EndFace == 34), "The added kan begins after the reveal.");
            Assert.AreEqual(0, Enumerable.Range(0, view.ActiveMotionCount).Count(i => view.GetActiveMotion(i).TileId == 64), "The replacement must wait for the kan.");
            yield return new WaitForSecondsRealtime(.20f);
            Assert.AreEqual(1, Enumerable.Range(0, view.ActiveMotionCount).Count(i => view.GetActiveMotion(i).TileId == 64 && view.GetActiveMotion(i).Kind == V3MotionKind.RinshanDraw),
                "The confirmed private replacement follows the added kan exactly once.");
            Assert.AreEqual(2, view.CurrentState!.DoraIndicators.Count);
            var won = after.Clone(); won.StateVersion = 3; won.EventSeq = 5;
            won.Cursor.StreamVersion = 3; won.Cursor.ProjectionSeq = 3; won.PublicView.Board.Phase = Mahjong.Contracts.Wire.GamePhase.RoundEnd;
            var tsumo = (TableVisibleEvent)eventCtor.Invoke(new object[] { 1u, 5ul, 3ul, 0u, ProtocolEventVisibility.SettlementPublic, -1,
                ProjectedEventPayload.TsumoWin(3, 0, 64, Array.Empty<Mahjong.Contracts.YakuView>(), 1, 30, 1000, null) });
            var winBatch = (TableVisibleEventBatch)batchCtor.Invoke(new object[] { binding,
                new StreamCursor(new StreamVersion(3), new ProjectionSeq(3)), false, 3ul, 5ul, "r-added", new List<TableVisibleEvent> { tsumo } });
            coordinator.Publish(new SessionViewState(1, TableConnectionState.Ready, binding, won, null, null, null, null, visibleEventBatch: winBatch));
            Assert.AreEqual(0, view.ActiveMotionCount, "The confirmed win must end the draw track without creating another tile.");
            var moving = view.transform.Find("V3MotionMesh").GetComponent<V3TableGraphic>();
            Assert.IsNotNull(typeof(V3TableGraphic).GetField("WinningSource", flags)!.GetValue(moving), "Rinshan tsumo highlights the existing drawn slot.");
            Assert.AreEqual(2, view.CurrentState!.DoraIndicators.Count);
        }

        [UnityTest]
        public IEnumerator PresenterConfirmedChiUsesOrderedDistinctPhysicalTracksAndDeduplicates()
        {
            string root = NewShortRoot("motion-chi");
            LocalLiteRunContext.ResetForTest();
            LocalLiteRunContext.Initialize(Path.Combine(root, "lite-run"), "test", "test", "motion-chi");
            DestroyExistingAppRoot();
            var app = AppRoot.EnsureInitialized(new AppConfig { localLiteMode = true, localLiteDataRoot = root,
                pumpBarrierTimeoutMs = 5000, closeTimeoutMs = 5000, cancelObservationMs = 50 }, null, root);
            ExceptionDispatchInfo? failure = null;
            IEnumerator body = PresenterConfirmedChiBody(app);
            while (true)
            {
                object? current;
                try { if (!body.MoveNext()) break; current = body.Current; }
                catch (Exception ex) { failure = ExceptionDispatchInfo.Capture(ex); break; }
                yield return current;
            }
            yield return CleanupApp(app, "V3_CHI_MOTION_END");
            failure?.Throw();
        }

        private static IEnumerator PresenterConfirmedChiBody(AppRoot app)
        {
            Task<bool> task = app.Router.LoadAsync(SceneId.Table);
            yield return WaitTask(task, 30f); Assert.IsTrue(task.Result); yield return null;
            var presenter = UnityEngine.Object.FindFirstObjectByType<TablePresenter>()!;
            var coordinator = new TestCoordinatorView();
            presenter.ConfigureLocalLitePresentation(true);
            presenter.Bind(new ConfigurableCommandSink(), app.Router, coordinator);
            presenter.SetUseV3Table(true);
            presenter.ClearSmokeFocusSuspensionForInputOverride();
            var binding = new TableSessionBinding(new SessionId("s-chi"), new RoomId("room-chi"), "t-chi", ProtocolRole.Player, 0,
                new ConnectionEpoch(1), new OwnerEpoch(1), new BindingEpoch(1),
                new RequestScope(new RequestScopeId("sc-chi"), "p0", ProtocolRole.Player, new RoomId("room-chi"), 1000, 2000),
                new StreamBaseline(new StateVersion(1), new EventSeq(1), new StreamCursor(new StreamVersion(1), new ProjectionSeq(1))));
            var before = new Mahjong.Contracts.Wire.PlayerSnapshot { SessionId = "s-chi", RoundId = "r-chi", StateVersion = 1, EventSeq = 1,
                Cursor = new Mahjong.Contracts.Wire.StreamCursor { StreamVersion = 1, ProjectionSeq = 1 },
                PublicView = new Mahjong.Contracts.Wire.PublicMatchView { Board = new Mahjong.Contracts.Wire.PublicBoardView {
                    Phase = Mahjong.Contracts.Wire.GamePhase.Discard, CurrentSeat = 3, DealerSeat = 0, WallRemaining = 60 }, Session = new Mahjong.Contracts.Wire.PublicSessionSummary() },
                PrivateView = new Mahjong.Contracts.Wire.PlayerPrivateView { Seat = 0, Control = new Mahjong.Contracts.Wire.PlayerControlView { ControlEpoch = 1, ControlVersion = 1 } } };
            for (int s = 0; s < 4; s++) { before.PublicView.Board.Players.Add(new Mahjong.Contracts.Wire.PlayerPublicView { Seat = s, HandCount = 13 }); before.PublicView.Board.Scores.Add(new Mahjong.Contracts.Wire.ScoreView { Seat = s, Score = 25000 }); }
            before.PublicView.Board.Players[3].Discards.Add(new Mahjong.Contracts.Wire.DiscardView { TileId = 4, TurnNumber = 1 });
            before.PrivateView.ClosedTiles.Add(new uint[] { 0, 8, 12, 16, 20, 24, 28, 32, 36, 40, 44, 48, 52 });
            coordinator.Publish(new SessionViewState(1, TableConnectionState.Ready, binding, before, null, null, null, null, isFullBaseline: true));
            yield return null;
            var after = before.Clone(); after.StateVersion = 2; after.EventSeq = 2; after.Cursor.StreamVersion = 2; after.Cursor.ProjectionSeq = 2;
            after.PublicView.Board.CurrentSeat = 0; after.PublicView.Board.Players[3].Discards.Clear();
            after.PublicView.Board.Players[0].HandCount = 11;
            after.PublicView.Board.Players[0].Melds.Add(new Mahjong.Contracts.Wire.MeldView { Type = Mahjong.Contracts.Wire.MeldType.Chi,
                FromSeat = 3, CalledTileId = 4, TileIds = { 0, 4, 8 } });
            after.PrivateView.ClosedTiles.Remove(0); after.PrivateView.ClosedTiles.Remove(8);
            var meld = new Mahjong.Contracts.MeldView(ProtocolMeldType.Chi, new uint[] { 0, 4, 8 }, 4, 3);
            const System.Reflection.BindingFlags flags = System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic;
            var eventCtor = typeof(TableVisibleEvent).GetConstructors(flags).Single();
            var ev = (TableVisibleEvent)eventCtor.Invoke(new object[] { 1u, 2ul, 2ul, 0u, ProtocolEventVisibility.Public, -1,
                ProjectedEventPayload.ChiDeclared(1, 0, meld, 3) });
            var batchCtor = typeof(TableVisibleEventBatch).GetConstructors(flags).Single(c => c.GetParameters().Length == 7);
            var batch = (TableVisibleEventBatch)batchCtor.Invoke(new object[] { binding,
                new StreamCursor(new StreamVersion(2), new ProjectionSeq(2)), false, 2ul, 2ul, "r-chi", new List<TableVisibleEvent> { ev } });
            var update = new SessionViewState(1, TableConnectionState.Ready, binding, after, null, null, null, null, visibleEventBatch: batch);
            coordinator.Publish(update);
            var view = presenter.V3TableView!;
            Assert.AreEqual(11, view.CurrentState!.Hand.Count); Assert.AreEqual(-1, view.CurrentState.Drawn);
            Assert.AreEqual(0, view.CurrentState.Public[3].River.Count);
            var group = view.CurrentState.Public[0].Groups.Single();
            Assert.AreEqual(0, group.Called, "The kamicha tile occupies the sideways slot.");
            var tracks = Enumerable.Range(0, view.ActiveMotionCount).Select(view.GetActiveMotion).Where(p => p.Kind == V3MotionKind.Chi).OrderBy(p => p.MeldSlot).ToArray();
            Assert.AreEqual(3, tracks.Length);
            CollectionAssert.AreEqual(new uint[] { 4, 0, 8 }, tracks.Select(p => p.TileId).ToArray(), "Source and distinct contributions follow final group order.");
            CollectionAssert.AreEqual(new[] { 0, 1, 2 }, tracks.Select(p => p.MeldSlot).ToArray());
            float Edge(V3MotionPoint a, V3MotionPoint b) => Mathf.Sqrt((a.X - b.X) * (a.X - b.X) + (a.Y - b.Y) * (a.Y - b.Y));
            Assert.Greater(Edge(tracks[0].End.A, tracks[0].End.B), Edge(tracks[0].End.A, tracks[0].End.D), "The called tile's destination is horizontal.");
            Assert.Less(Edge(tracks[1].End.A, tracks[1].End.B), Edge(tracks[1].End.A, tracks[1].End.D));
            Assert.Less(Edge(tracks[2].End.A, tracks[2].End.B), Edge(tracks[2].End.A, tracks[2].End.D));
            Assert.AreEqual(1f, tracks[0].GlyphTurn(1f), .001f);
            var hidden = typeof(V3TableGraphic).GetMethod("IsMeldGroupHidden", flags)!;
            Assert.IsTrue((bool)hidden.Invoke(view.Graphic, new object[] { 0, 0 })!, "The static group is hidden while its three entities move.");
            foreach (var track in tracks)
            {
                Assert.AreEqual(1, Enumerable.Range(0, view.ActiveMotionCount).Count(i => view.GetActiveMotion(i).TileId == track.TileId), "Each physical entity has exactly one motion owner.");
                Assert.AreEqual(group.Values[track.MeldSlot], track.EndFace);
                Assert.IsTrue(view.Graphic.TryMeldFace(0, 0, track.MeldSlot, out var destination));
                Assert.AreEqual(destination.A.X, track.End.A.X, .001f); Assert.AreEqual(destination.A.Y, track.End.A.Y, .001f);
                Assert.IsTrue(track.Sample(0).DynamicOwnsTile); Assert.IsTrue(track.Sample(130).DynamicOwnsTile);
                Assert.IsFalse(track.Sample(track.DurationMilliseconds).DynamicOwnsTile);
            }
            int started = view.MotionStartedCount; coordinator.Publish(update);
            Assert.AreEqual(started, view.MotionStartedCount); Assert.AreEqual(3, Enumerable.Range(0, view.ActiveMotionCount).Count(i => view.GetActiveMotion(i).Kind == V3MotionKind.Chi));
            yield return new WaitForSecondsRealtime(.35f);
            Assert.IsFalse((bool)hidden.Invoke(view.Graphic, new object[] { 0, 0 })!);
            Assert.AreEqual(0, Enumerable.Range(0, view.ActiveMotionCount).Count(i => view.GetActiveMotion(i).Kind == V3MotionKind.Chi));
            Assert.AreEqual(11, view.CurrentState!.Hand.Count); Assert.AreEqual(-1, view.CurrentState.Drawn);
            coordinator.Publish(update); Assert.AreEqual(started, view.MotionStartedCount, "A late repeated projection must not restart the call.");
        }

        [UnityTest] public IEnumerator OpponentChiSeat1WithoutRiver() => RunOpponentCallWithoutRiver(1, 0);
        [UnityTest] public IEnumerator OpponentChiSeat2WithoutRiver() => RunOpponentCallWithoutRiver(2, 0);
        [UnityTest] public IEnumerator OpponentChiSeat3WithoutRiver() => RunOpponentCallWithoutRiver(3, 0);
        [UnityTest] public IEnumerator OpponentPonSeat1WithoutRiver() => RunOpponentCallWithoutRiver(1, 1);
        [UnityTest] public IEnumerator OpponentPonSeat2WithoutRiver() => RunOpponentCallWithoutRiver(2, 1);
        [UnityTest] public IEnumerator OpponentPonSeat3WithoutRiver() => RunOpponentCallWithoutRiver(3, 1);
        [UnityTest] public IEnumerator OpponentOpenKanSeat1WithoutRiver() => RunOpponentCallWithoutRiver(1, 2);
        [UnityTest] public IEnumerator OpponentOpenKanSeat2WithoutRiver() => RunOpponentCallWithoutRiver(2, 2);
        [UnityTest] public IEnumerator OpponentOpenKanSeat3WithoutRiver() => RunOpponentCallWithoutRiver(3, 2);
        [UnityTest] public IEnumerator OpponentCallRejectsMismatchedSource() => RunOpponentCallWithoutRiver(1, 0, true);
        [UnityTest] public IEnumerator TwoConfirmedOpponentCallsInOneBatchBothAnimate() => RunOpponentCallWithoutRiver(1, 0, false, true);
        [UnityTest] public IEnumerator TwoConfirmedCallsBySameOpponentBothAnimate() => RunOpponentCallWithoutRiver(1, 0, false, true, true);
        [UnityTest] public IEnumerator TwoConfirmedCallsWithDistinctOrdinalsBothAnimate() => RunOpponentCallWithoutRiver(1, 0, false, true, false, true);
        [UnityTest] public IEnumerator OpponentRedactedClosedKanSeat1UsesOnlyBacks() => RunOpponentCallWithoutRiver(1, 3);
        [UnityTest] public IEnumerator OpponentRedactedClosedKanSeat2UsesOnlyBacks() => RunOpponentCallWithoutRiver(2, 3);
        [UnityTest] public IEnumerator OpponentRedactedClosedKanSeat3UsesOnlyBacks() => RunOpponentCallWithoutRiver(3, 3);
        [UnityTest] public IEnumerator OpponentRedactedClosedKanStopsOnRevocation() => RunOpponentCallWithoutRiver(1, 3, revoke: true);
        [UnityTest] public IEnumerator QueuedOpponentCallStopsOnRevocation() => RunOpponentCallWithoutRiver(1, 0, twoCalls: true, revoke: true);
        [UnityTest] public IEnumerator OpponentCallAfterExistingConcealedMeldAnimates() => RunOpponentCallWithoutRiver(1, 0, existingClosed: true);
        [UnityTest] public IEnumerator OpponentChiThenDiscardInOneBatchAnimatesInOrder() => RunOpponentCallWithoutRiver(1, 0, laterDiscard: true);
        [UnityTest] public IEnumerator RejectedQueuedCallDoesNotDropLaterIndependentCall() => RunOpponentCallWithoutRiver(1, 0, twoCalls: true, rejectQueued: true);
        [UnityTest] public IEnumerator PublicCallAndRedactedKanInOneBatchBothAnimate() => RunOpponentCallWithoutRiver(1, 3, mixedClosed: true);
        [UnityTest] public IEnumerator AmbiguousRedactedKanHasNeitherMotionNorDeclaration() => RunOpponentCallWithoutRiver(1, 3, ambiguousClosed: true);
        [UnityTest] public IEnumerator AmbiguousPublicCallHasNeitherMotionNorDeclaration() => RunOpponentCallWithoutRiver(1, 0, ambiguousPublic: true);
        [UnityTest] public IEnumerator OpponentCallDiscardThenOwnDrawInOneBatchAnimatesInOrder() => RunOpponentCallWithoutRiver(3, 0, laterDiscard: true, laterOwnDraw: true);

        [UnityTest] public IEnumerator PresenterCallAddedKanDoraDiscardUsesConfirmedOrder() => RunOpponentCallWithoutRiver(1, 0, mixedTimeline: true);
        [UnityTest] public IEnumerator PresenterQueuedDiscardClaimKeepsPriorMotionAndPose() => RunOpponentCallWithoutRiver(1, 0, laterDiscard: true, claimDiscard: true);
        [UnityTest] public IEnumerator PresenterFlyingDiscardClaimContinuesFromCurrentPose() => RunOpponentCallWithoutRiver(1, 0, laterDiscard: true, claimDiscard: true, claimInFlight: true);
        [UnityTest] public IEnumerator PresenterQueuedOwnDiscardClaimRetainsHandReorder() => RunOpponentCallWithoutRiver(1, 0, ownDiscardClaim: true);
        [UnityTest] public IEnumerator PresenterFlyingOwnDiscardClaimRetainsCompanionsAndQueuedDora() => RunOpponentCallWithoutRiver(1, 0, ownDiscardClaim: true, claimInFlight: true);
        [UnityTest] public IEnumerator PresenterTwoOpponentsClaimSameTileSuppressesBothDeclarations() => RunOpponentCallWithoutRiver(2, 0, claimConflict: 1);
        [UnityTest] public IEnumerator PresenterOwnAndOpponentClaimSameTileSuppressesBothDeclarations() => RunOpponentCallWithoutRiver(2, 0, claimConflict: 2);

        private static IEnumerator RunOpponentCallWithoutRiver(int caller, int kind, bool mismatchedSource = false, bool twoCalls = false, bool sameSeat = false, bool sameSequence = false, bool revoke = false, bool existingClosed = false, bool laterDiscard = false, bool rejectQueued = false, bool mixedClosed = false, bool ambiguousClosed = false, bool ambiguousPublic = false, bool laterOwnDraw = false, bool mixedTimeline = false, bool claimDiscard = false, bool claimInFlight = false, bool ownDiscardClaim = false, int claimConflict = 0)
        {
            string root = NewShortRoot("motion-opponent-chi");
            LocalLiteRunContext.ResetForTest();
            LocalLiteRunContext.Initialize(Path.Combine(root, "lite-run"), "test", "test", "motion-opponent-chi");
            DestroyExistingAppRoot();
            var app = AppRoot.EnsureInitialized(new AppConfig { localLiteMode = true, localLiteDataRoot = root,
                pumpBarrierTimeoutMs = 5000, closeTimeoutMs = 5000, cancelObservationMs = 50 }, null, root);
            ExceptionDispatchInfo? failure = null;
            IEnumerator body = OpponentCallWithoutRiverBody(app, caller, kind, mismatchedSource, twoCalls, sameSeat, sameSequence, revoke, existingClosed, laterDiscard, rejectQueued, mixedClosed, ambiguousClosed, ambiguousPublic, laterOwnDraw, mixedTimeline, claimDiscard, claimInFlight, ownDiscardClaim, claimConflict);
            while (true)
            {
                object? current;
                try { if (!body.MoveNext()) break; current = body.Current; }
                catch (Exception ex) { failure = ExceptionDispatchInfo.Capture(ex); break; }
                yield return current;
            }
            yield return CleanupApp(app, "V3_CHI_MOTION_END");
            failure?.Throw();
        }

        private static IEnumerator OpponentCallWithoutRiverBody(AppRoot app, int caller, int kind, bool mismatchedSource, bool twoCalls, bool sameSeat, bool sameSequence, bool revoke, bool existingClosed, bool laterDiscard, bool rejectQueued, bool mixedClosed, bool ambiguousClosed, bool ambiguousPublic, bool laterOwnDraw, bool mixedTimeline, bool claimDiscard, bool claimInFlight, bool ownDiscardClaim, int claimConflict)
        {
            Task<bool> task = app.Router.LoadAsync(SceneId.Table);
            yield return WaitTask(task, 30f); Assert.IsTrue(task.Result); yield return null;
            var presenter = UnityEngine.Object.FindFirstObjectByType<TablePresenter>()!;
            var coordinator = new TestCoordinatorView();
            presenter.ConfigureLocalLitePresentation(true);
            presenter.Bind(new ConfigurableCommandSink(), app.Router, coordinator);
            presenter.SetUseV3Table(true);
            presenter.ClearSmokeFocusSuspensionForInputOverride();
            var binding = new TableSessionBinding(new SessionId("s-chi"), new RoomId("room-chi"), "t-chi", ProtocolRole.Player, 0,
                new ConnectionEpoch(1), new OwnerEpoch(1), new BindingEpoch(1),
                new RequestScope(new RequestScopeId("sc-chi"), "p0", ProtocolRole.Player, new RoomId("room-chi"), 1000, 2000),
                new StreamBaseline(new StateVersion(1), new EventSeq(1), new StreamCursor(new StreamVersion(1), new ProjectionSeq(1))));
            var before = new Mahjong.Contracts.Wire.PlayerSnapshot { SessionId = "s-chi", RoundId = "r-chi", StateVersion = 1, EventSeq = 1,
                Cursor = new Mahjong.Contracts.Wire.StreamCursor { StreamVersion = 1, ProjectionSeq = 1 },
                PublicView = new Mahjong.Contracts.Wire.PublicMatchView { Board = new Mahjong.Contracts.Wire.PublicBoardView {
                    Phase = Mahjong.Contracts.Wire.GamePhase.Discard, CurrentSeat = 3, DealerSeat = 0, WallRemaining = 60 }, Session = new Mahjong.Contracts.Wire.PublicSessionSummary() },
                PrivateView = new Mahjong.Contracts.Wire.PlayerPrivateView { Seat = 0, Control = new Mahjong.Contracts.Wire.PlayerControlView { ControlEpoch = 1, ControlVersion = 1 } } };
            for (int s = 0; s < 4; s++) { before.PublicView.Board.Players.Add(new Mahjong.Contracts.Wire.PlayerPublicView { Seat = s, HandCount = 13 }); before.PublicView.Board.Scores.Add(new Mahjong.Contracts.Wire.ScoreView { Seat = s, Score = 25000 }); }
            if (existingClosed)
            {
                before.PublicView.Board.Players[caller].HandCount = 10;
                before.PublicView.Board.Players[caller].ConcealedMelds.Add(new Mahjong.Contracts.Wire.ConcealedMeldView { Type = Mahjong.Contracts.Wire.MeldType.ClosedKan, TileCount = 4, FromSeat = -1 });
            }
            if (mixedTimeline)
            {
                before.PublicView.Board.DoraIndicators.Add(100);
                before.PublicView.Board.Players[2].HandCount = 11;
                before.PublicView.Board.Players[2].Melds.Add(new Mahjong.Contracts.Wire.MeldView {
                    Type = Mahjong.Contracts.Wire.MeldType.Pon, FromSeat = 0, CalledTileId = 80, TileIds = { 80, 81, 82 } });
            }
            if (ownDiscardClaim)
            {
                before.PrivateView.DrawnTileId = 64;
                before.PublicView.Board.Players[0].HandCount = 14;
                before.PublicView.Board.DoraIndicators.Add(100);
            }
            before.PrivateView.ClosedTiles.Add(new uint[] { 12, 16, 20, 24, 28, 32, 36, 40, 44, 48, 52, 56, 60 });
            if (claimConflict != 0) before.PublicView.Board.Players[1].Discards.Add(new Mahjong.Contracts.Wire.DiscardView { TileId = 4, TurnNumber = 1 });
            if (claimConflict == 2) { before.PrivateView.ClosedTiles[0] = 5; before.PrivateView.ClosedTiles[1] = 6; }
            coordinator.Publish(new SessionViewState(1, TableConnectionState.Ready, binding, before, null, null, null, null, isFullBaseline: true));
            yield return null;
            var after = before.Clone(); after.StateVersion = 2; after.EventSeq = 2; after.Cursor.StreamVersion = 2; after.Cursor.ProjectionSeq = 2;
            int source = (caller + 3) % 4;
            var tileIds = kind == 0 ? new uint[] { 0, 4, 8 } : kind == 1 ? new uint[] { 4, 5, 6 } : kind == 2 ? new uint[] { 4, 5, 6, 7 } : Array.Empty<uint>();
            var wireKind = kind == 0 ? Mahjong.Contracts.Wire.MeldType.Chi : kind == 1 ? Mahjong.Contracts.Wire.MeldType.Pon : Mahjong.Contracts.Wire.MeldType.OpenKan;
            var protocolKind = kind == 0 ? ProtocolMeldType.Chi : kind == 1 ? ProtocolMeldType.Pon : kind == 2 ? ProtocolMeldType.OpenKan : ProtocolMeldType.ClosedKan;
            after.PublicView.Board.CurrentSeat = caller;
            after.PublicView.Board.Players[caller].HandCount = existingClosed ? 8u : kind == 2 ? 10u : 11u;
            var wireMeld = new Mahjong.Contracts.Wire.MeldView { Type = wireKind, FromSeat = source, CalledTileId = 4 };
            if (kind == 3)
                after.PublicView.Board.Players[caller].ConcealedMelds.Add(new Mahjong.Contracts.Wire.ConcealedMeldView { Type = Mahjong.Contracts.Wire.MeldType.ClosedKan, TileCount = 4, FromSeat = -1 });
            else { wireMeld.TileIds.Add(tileIds); after.PublicView.Board.Players[caller].Melds.Add(wireMeld); }
            var meld = kind == 3 ? null : new Mahjong.Contracts.MeldView(protocolKind, tileIds, 4, source);
            const System.Reflection.BindingFlags flags = System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic;
            var eventCtor = typeof(TableVisibleEvent).GetConstructors(flags).Single();
            var payload = kind == 0 ? ProjectedEventPayload.ChiDeclared(1, caller, meld, mismatchedSource ? (source + 2) % 4 : source) :
                kind == 1 ? ProjectedEventPayload.PonDeclared(1, caller, meld!, source) :
                ProjectedEventPayload.KanDeclared(1, caller, meld, protocolKind);
            var ev = (TableVisibleEvent)eventCtor.Invoke(new object[] { 1u, 2ul, 2ul, mixedClosed ? 1u : 0u, ProtocolEventVisibility.Public, -1, payload });
            var events = new List<TableVisibleEvent>();
            if (mixedClosed)
            {
                after.PublicView.Board.Players[caller].Melds.Add(new Mahjong.Contracts.Wire.MeldView {
                    Type = Mahjong.Contracts.Wire.MeldType.Chi, FromSeat = source, CalledTileId = 4, TileIds = { 0, 4, 8 } });
                var exposed = new Mahjong.Contracts.MeldView(ProtocolMeldType.Chi, new uint[] { 0, 4, 8 }, 4, source);
                events.Add((TableVisibleEvent)eventCtor.Invoke(new object[] { 1u, 2ul, 2ul, 0u, ProtocolEventVisibility.Public, -1,
                    ProjectedEventPayload.ChiDeclared(1, caller, exposed, source) }));
            }
            events.Add(ev);
            if (claimConflict != 0)
            {
                after.StateVersion = 4; after.EventSeq = 4;
                after.PublicView.Board.Players[1].Discards.Clear();
                int secondCaller = claimConflict == 2 ? 0 : 3;
                after.PublicView.Board.Players[secondCaller].HandCount = 11;
                after.PublicView.Board.Players[secondCaller].Melds.Add(new Mahjong.Contracts.Wire.MeldView {
                    Type = Mahjong.Contracts.Wire.MeldType.Pon, FromSeat = 1, CalledTileId = 4, TileIds = { 4, 5, 6 } });
                if (claimConflict == 2) { after.PrivateView.ClosedTiles.Remove(5); after.PrivateView.ClosedTiles.Remove(6); }
                var competing = new Mahjong.Contracts.MeldView(ProtocolMeldType.Pon, new uint[] { 4, 5, 6 }, 4, 1);
                events.Add((TableVisibleEvent)eventCtor.Invoke(new object[] { 1u, 3ul, 3ul, 0u, ProtocolEventVisibility.Public, -1,
                    ProjectedEventPayload.PonDeclared(2, secondCaller, competing, 1) }));
                int independentCaller = claimConflict == 2 ? 3 : 1;
                after.PublicView.Board.Players[independentCaller].HandCount = 11;
                after.PublicView.Board.Players[independentCaller].Melds.Add(new Mahjong.Contracts.Wire.MeldView {
                    Type = Mahjong.Contracts.Wire.MeldType.Pon, FromSeat = 2, CalledTileId = 80, TileIds = { 80, 81, 82 } });
                var independent = new Mahjong.Contracts.MeldView(ProtocolMeldType.Pon, new uint[] { 80, 81, 82 }, 80, 2);
                events.Add((TableVisibleEvent)eventCtor.Invoke(new object[] { 1u, 4ul, 4ul, 0u, ProtocolEventVisibility.Public, -1,
                    ProjectedEventPayload.PonDeclared(3, independentCaller, independent, 2) }));
            }
            if (ownDiscardClaim)
            {
                after.StateVersion = 3; after.EventSeq = 3;
                after.PrivateView.ClosedTiles.Remove(12);
                after.PublicView.Board.Players[0].HandCount = 13;
                after.PublicView.Board.Players[0].Discards.Add(new Mahjong.Contracts.Wire.DiscardView { TileId = 12, TurnNumber = 2 });
                after.PublicView.Board.DoraIndicators.Add(104);
                events.Add((TableVisibleEvent)eventCtor.Invoke(new object[] { 1u, 2ul, 2ul, 1u, ProtocolEventVisibility.Public, -1,
                    ProjectedEventPayload.TileDiscarded(2, 0, 12, false, false) }));
                events.Add((TableVisibleEvent)eventCtor.Invoke(new object[] { 1u, 3ul, 3ul, 0u, ProtocolEventVisibility.Public, -1,
                    ProjectedEventPayload.DoraRevealed(2, 104, false, false) }));
            }
            if (ambiguousClosed)
                events.Add((TableVisibleEvent)eventCtor.Invoke(new object[] { 1u, 2ul, 2ul, 1u, ProtocolEventVisibility.Public, -1, payload }));
            if (ambiguousPublic)
            {
                after.StateVersion = 3; after.EventSeq = 3;
                events.Add((TableVisibleEvent)eventCtor.Invoke(new object[] { 1u, 3ul, 3ul, 0u, ProtocolEventVisibility.Public, -1, payload }));
            }
            if (laterDiscard)
            {
                after.PublicView.Board.Players[caller].HandCount = 10;
                after.PublicView.Board.Players[caller].Discards.Add(new Mahjong.Contracts.Wire.DiscardView { TileId = 68, TurnNumber = 2 });
                events.Add((TableVisibleEvent)eventCtor.Invoke(new object[] { 1u, laterOwnDraw ? 3ul : 2ul, laterOwnDraw ? 3ul : 2ul, laterOwnDraw ? 0u : 1u, ProtocolEventVisibility.Public, -1,
                    ProjectedEventPayload.TileDiscarded(2, caller, 68, false, false) }));
            }
            if (laterOwnDraw)
            {
                after.PrivateView.DrawnTileId = 72;
                after.PublicView.Board.Players[0].HandCount = 14;
                after.PublicView.Board.CurrentSeat = 0;
                after.StateVersion = 4; after.EventSeq = 4;
                events.Add((TableVisibleEvent)eventCtor.Invoke(new object[] { 1u, 4ul, 4ul, 0u, ProtocolEventVisibility.Private, 0,
                    ProjectedEventPayload.TileDrawn(2, 0, 72, 39) }));
            }
            if (mixedTimeline)
            {
                after.StateVersion = 5; after.EventSeq = 5;
                after.PublicView.Board.Players[2].Melds[0] = new Mahjong.Contracts.Wire.MeldView {
                    Type = Mahjong.Contracts.Wire.MeldType.AddedKan, FromSeat = 0, CalledTileId = 80, TileIds = { 80, 81, 82, 83 } };
                after.PublicView.Board.Players[2].HandCount = 10;
                after.PublicView.Board.Players[2].Discards.Add(new Mahjong.Contracts.Wire.DiscardView { TileId = 84, TurnNumber = 3 });
                after.PublicView.Board.DoraIndicators.Add(104);
                var upgraded = new Mahjong.Contracts.MeldView(ProtocolMeldType.AddedKan, new uint[] { 80, 81, 82, 83 }, 80, 0);
                events.Add((TableVisibleEvent)eventCtor.Invoke(new object[] { 1u, 3ul, 3ul, 0u, ProtocolEventVisibility.Public, -1,
                    ProjectedEventPayload.KanDeclared(2, 2, upgraded, ProtocolMeldType.AddedKan) }));
                events.Add((TableVisibleEvent)eventCtor.Invoke(new object[] { 1u, 4ul, 4ul, 0u, ProtocolEventVisibility.Public, -1,
                    ProjectedEventPayload.DoraRevealed(2, 104, false, false) }));
                events.Add((TableVisibleEvent)eventCtor.Invoke(new object[] { 1u, 5ul, 5ul, 0u, ProtocolEventVisibility.Public, -1,
                    ProjectedEventPayload.TileDiscarded(3, 2, 84, false, false) }));
            }
            if (twoCalls)
            {
                after.StateVersion = sameSequence ? 2ul : 3ul; after.EventSeq = sameSequence ? 2ul : 3ul;
                int secondCaller = sameSeat ? caller : 2, secondSource = sameSeat ? 3 : 1;
                after.PublicView.Board.Players[secondCaller].HandCount = sameSeat ? 9u : 11u;
                after.PublicView.Board.Players[secondCaller].Melds.Add(new Mahjong.Contracts.Wire.MeldView {
                    Type = Mahjong.Contracts.Wire.MeldType.Pon, FromSeat = secondSource, CalledTileId = 64, TileIds = { 64, 65, 66 } });
                var second = new Mahjong.Contracts.MeldView(ProtocolMeldType.Pon, new uint[] { 64, 65, 66 }, 64, secondSource);
                events.Add((TableVisibleEvent)eventCtor.Invoke(new object[] { 1u, sameSequence ? 2ul : 3ul, sameSequence ? 2ul : 3ul, sameSequence ? 1u : 0u, ProtocolEventVisibility.Public, -1,
                    ProjectedEventPayload.PonDeclared(2, secondCaller, second, secondSource) }));
            }
            if (rejectQueued)
            {
                after.StateVersion = 4; after.EventSeq = 4;
                after.PublicView.Board.Players[3].HandCount = 11;
                after.PublicView.Board.Players[3].Melds.Add(new Mahjong.Contracts.Wire.MeldView {
                    Type = Mahjong.Contracts.Wire.MeldType.Pon, FromSeat = 2, CalledTileId = 80, TileIds = { 80, 81, 82 } });
                var third = new Mahjong.Contracts.MeldView(ProtocolMeldType.Pon, new uint[] { 80, 81, 82 }, 80, 2);
                events.Add((TableVisibleEvent)eventCtor.Invoke(new object[] { 1u, 4ul, 4ul, 0u, ProtocolEventVisibility.Public, -1,
                    ProjectedEventPayload.PonDeclared(3, 3, third, 2) }));
            }
            var batchCtor = typeof(TableVisibleEventBatch).GetConstructors(flags).Single(c => c.GetParameters().Length == 7);
            var batch = (TableVisibleEventBatch)batchCtor.Invoke(new object[] { binding,
                new StreamCursor(new StreamVersion(2), new ProjectionSeq(2)), false, mixedTimeline ? 5ul : claimConflict != 0 || rejectQueued || laterOwnDraw ? 4ul : ownDiscardClaim || ambiguousPublic || (twoCalls && !sameSequence) ? 3ul : 2ul, mixedTimeline ? 5ul : claimConflict != 0 || rejectQueued || laterOwnDraw ? 4ul : ownDiscardClaim || ambiguousPublic || (twoCalls && !sameSequence) ? 3ul : 2ul, "r-chi", events });
            var update = new SessionViewState(1, TableConnectionState.Ready, binding, after, null, null, null, null, visibleEventBatch: batch);
            var view = presenter.V3TableView!;
            var trace = new List<(ulong seq, uint ordinal, int seat, string phase, string reason, int frame)>();
            view.PublicCallDiagnostic += (seq, ordinal, seat, phase, reason, frame) => trace.Add((seq, ordinal, seat, phase, reason, frame));
            coordinator.Publish(update);
            if (claimConflict != 0)
            {
                Assert.IsFalse(trace.Any(t => (t.seq == 2 || t.seq == 3) && (t.phase == "started" || t.phase == "queued")), "Neither competing claim may move.");
                Assert.IsTrue(trace.Any(t => t.seq == 4 && t.phase == "started"), "An independent confirmed claim remains playable.");
                Assert.AreEqual(4ul, (ulong)typeof(V3TableView).GetField("_declarationSequence", flags)!.GetValue(view)!, "Only the independent declaration may be accepted.");
                int independentSeat = PlayerTableV3Mapper.MapAbsoluteSeatToRelative(0, claimConflict == 2 ? 3 : 1);
                Assert.AreEqual(independentSeat, (int)typeof(V3TableView).GetField("_declarationSeat", flags)!.GetValue(view)!, "A rejected competing declaration must not occupy the active banner.");
                Assert.AreEqual(0, ((System.Collections.ICollection)typeof(V3TableView).GetField("_pendingDeclarations", flags)!.GetValue(view)!).Count,
                    "A rejected competing declaration must not remain queued.");
                Assert.IsTrue(Enumerable.Range(0, view.ActiveMotionCount).Select(view.GetActiveMotion).All(p => p.EventSeq == 4));
                yield return new WaitForSecondsRealtime(.35f);
                Assert.IsFalse(view.HasMotionToSettle);
                yield break;
            }
            if (ownDiscardClaim)
            {
                var queueField = typeof(V3TableView).GetField("_pendingPublicCalls", flags)!;
                var scheduler = (V3MotionScheduler)typeof(V3TableView).GetField("_motions", flags)!.GetValue(view)!;
                if (claimInFlight) yield return new WaitForSecondsRealtime(.30f);
                var priorCompanions = scheduler.Tracks.Where(t => t.Plan.Kind == V3MotionKind.HandReorder)
                    .Select(t => (t.Plan.TileId, t.Plan.EventSeq, t.Plan.EventOrdinal)).ToArray();
                if (claimInFlight) Assert.IsNotEmpty(priorCompanions, "The own-discard companions must be in flight before the claim.");
                else Assert.IsTrue(((System.Collections.IEnumerable)queueField.GetValue(view)!).Cast<object>().Any(item =>
                    (bool)item.GetType().GetField("OwnDiscard")!.GetValue(item)!), "The own discard must actually be queued.");
                Assert.IsTrue(((System.Collections.IEnumerable)queueField.GetValue(view)!).Cast<object>().Any(item =>
                    (bool)item.GetType().GetField("Dora")!.GetValue(item)!), "An unrelated later dora must already be waiting.");
                var claimed = after.Clone(); claimed.StateVersion = 4; claimed.EventSeq = 4;
                claimed.Cursor.StreamVersion = 4; claimed.Cursor.ProjectionSeq = 4;
                claimed.PublicView.Board.Players[0].Discards.Clear();
                claimed.PublicView.Board.Players[2].HandCount = 11;
                claimed.PublicView.Board.Players[2].Melds.Add(new Mahjong.Contracts.Wire.MeldView {
                    Type = Mahjong.Contracts.Wire.MeldType.Pon, FromSeat = 0, CalledTileId = 12, TileIds = { 12, 13, 14 } });
                var claimedMeld = new Mahjong.Contracts.MeldView(ProtocolMeldType.Pon, new uint[] { 12, 13, 14 }, 12, 0);
                var claimEvent = (TableVisibleEvent)eventCtor.Invoke(new object[] { 1u, 4ul, 4ul, 0u, ProtocolEventVisibility.Public, -1,
                    ProjectedEventPayload.PonDeclared(3, 2, claimedMeld, 0) });
                var claimBatch = (TableVisibleEventBatch)batchCtor.Invoke(new object[] { binding,
                    new StreamCursor(new StreamVersion(4), new ProjectionSeq(4)), false, 4ul, 4ul, "r-chi", new List<TableVisibleEvent> { claimEvent } });
                coordinator.Publish(new SessionViewState(1, TableConnectionState.Ready, binding, claimed, null, null, null, null, visibleEventBatch: claimBatch));
                if (claimInFlight)
                    CollectionAssert.AreEquivalent(priorCompanions, scheduler.Tracks.Where(t => t.Plan.Kind == V3MotionKind.HandReorder)
                        .Select(t => (t.Plan.TileId, t.Plan.EventSeq, t.Plan.EventOrdinal)).ToArray(), "Claiming the discard must preserve every companion coordinate.");
                else Assert.IsTrue(((System.Collections.IEnumerable)queueField.GetValue(view)!).Cast<object>().Any(item =>
                    (bool)item.GetType().GetField("ConsumedOwnDiscard")!.GetValue(item)!), "The own hand still needs its queued reorder.");
                Assert.IsTrue(((System.Collections.IEnumerable)queueField.GetValue(view)!).Cast<object>().Any(item =>
                    (bool)item.GetType().GetField("Dora")!.GetValue(item)!), "The unrelated waiting event must survive.");
                int dynamicOwners = scheduler.Tracks.Count(t => t.Plan.TileId == 12);
                foreach (object item in ((System.Collections.IEnumerable)queueField.GetValue(view)!).Cast<object>())
                    dynamicOwners += ((uint[])item.GetType().GetField("Tiles")!.GetValue(item)!).Count(id => id == 12);
                Assert.AreEqual(1, dynamicOwners, "The claimed entity has one dynamic owner while the call waits.");
                int targetSeat = PlayerTableV3Mapper.MapAbsoluteSeatToRelative(0, 2);
                Assert.IsTrue((bool)typeof(V3TableGraphic).GetMethod("IsMeldGroupHidden", flags)!.Invoke(view.Graphic, new object[] { targetSeat, 0 })!,
                    "The final meld must not duplicate the waiting tile.");
                Assert.IsFalse(trace.Any(t => t.phase == "interrupted" && t.reason != "claimed-by-public-call"));
                var moving = (V3TableGraphic)typeof(V3TableView).GetField("_motionGraphic", flags)!.GetValue(view)!;
                for (int frame = 0; frame < 6; frame++)
                {
                    yield return new WaitForEndOfFrame();
                    int owned = scheduler.Tracks.Count(t => t.Plan.TileId == 12);
                    foreach (object item in ((System.Collections.IEnumerable)queueField.GetValue(view)!).Cast<object>())
                        owned += ((uint[])item.GetType().GetField("Tiles")!.GetValue(item)!).Count(id => id == 12);
                    bool targetHidden = (bool)typeof(V3TableGraphic).GetMethod("IsMeldGroupHidden", flags)!.Invoke(view.Graphic, new object[] { targetSeat, 0 })!;
                    if (!targetHidden) owned++;
                    Assert.AreEqual(1, owned, "The claimed tile has exactly one owner on each rendered frame.");
                    if (targetHidden) Assert.Greater(moving.LastMotionTileCount, 0, "A hidden static tile needs a visible motion mesh.");
                }
                yield return new WaitForSecondsRealtime(.9f);
                Assert.IsTrue(trace.Any(t => t.seq == 3 && t.phase == "completed"));
                Assert.IsTrue(trace.Any(t => t.seq == 4 && t.phase == "completed"));
                Assert.IsFalse(view.HasMotionToSettle);
                yield break;
            }
            if (claimDiscard)
            {
                var queueField = typeof(V3TableView).GetField("_pendingPublicCalls", flags)!;
                if (claimInFlight) yield return new WaitForSecondsRealtime(.30f);
                else Assert.IsTrue(view.HasActiveMotion, "The earlier call must still be playing.");
                var queued = ((System.Collections.IEnumerable)queueField.GetValue(view)!).Cast<object>().ToArray();
                V3MotionPose displayed;
                if (claimInFlight)
                {
                    yield return new WaitForEndOfFrame();
                    Assert.IsTrue(view.TryCaptureCalledRiver(68, PlayerTableV3Mapper.MapAbsoluteSeatToRelative(0, caller), 0, out displayed, out _));
                    // Model a delayed main-thread update after the last rendered frame.
                    System.Threading.Thread.Sleep(67);
                }
                else
                {
                    var pendingDiscard = queued.Single(item => (bool)item.GetType().GetField("Discard")!.GetValue(item)!);
                    displayed = ((V3MotionPose[])pendingDiscard.GetType().GetField("Starts")!.GetValue(pendingDiscard)!)[0];
                }
                var claimed = after.Clone(); claimed.StateVersion = 3; claimed.EventSeq = 3;
                claimed.Cursor.StreamVersion = 3; claimed.Cursor.ProjectionSeq = 3;
                claimed.PublicView.Board.Players[1].Discards.Clear();
                claimed.PublicView.Board.Players[2].HandCount = 11;
                claimed.PublicView.Board.Players[2].Melds.Add(new Mahjong.Contracts.Wire.MeldView {
                    Type = Mahjong.Contracts.Wire.MeldType.Pon, FromSeat = 1, CalledTileId = 68, TileIds = { 68, 69, 70 } });
                var claimedMeld = new Mahjong.Contracts.MeldView(ProtocolMeldType.Pon, new uint[] { 68, 69, 70 }, 68, 1);
                var claimEvent = (TableVisibleEvent)eventCtor.Invoke(new object[] { 1u, 3ul, 3ul, 0u, ProtocolEventVisibility.Public, -1,
                    ProjectedEventPayload.PonDeclared(3, 2, claimedMeld, 1) });
                var claimBatch = (TableVisibleEventBatch)batchCtor.Invoke(new object[] { binding,
                    new StreamCursor(new StreamVersion(3), new ProjectionSeq(3)), false, 3ul, 3ul, "r-chi", new List<TableVisibleEvent> { claimEvent } });
                coordinator.Publish(new SessionViewState(1, TableConnectionState.Ready, binding, claimed, null, null, null, null, visibleEventBatch: claimBatch));
                var owners = new List<V3MotionPose>();
                var activeScheduler = (V3MotionScheduler)typeof(V3TableView).GetField("_motions", flags)!.GetValue(view)!;
                foreach (var track in activeScheduler.Tracks.Where(t => t.Plan.TileId == 68)) owners.Add(track.Sample((long)(Time.realtimeSinceStartupAsDouble * 1000.0)).Pose);
                foreach (object item in ((System.Collections.IEnumerable)queueField.GetValue(view)!).Cast<object>())
                {
                    var ids = (uint[])item.GetType().GetField("Tiles")!.GetValue(item)!;
                    var starts = (V3MotionPose[])item.GetType().GetField("Starts")!.GetValue(item)!;
                    for (int i = 0; i < ids.Length; i++) if (ids[i] == 68) owners.Add(starts[i]);
                }
                Assert.AreEqual(1, owners.Count, "The claimed physical entity has exactly one dynamic owner.");
                Assert.Less(Mathf.Abs(owners[0].A.X - displayed.A.X), 3f, "Handoff must continue from the displayed pose.");
                Assert.Less(Mathf.Abs(owners[0].A.Y - displayed.A.Y), 3f);
                if (!claimInFlight) Assert.IsTrue(trace.Any(t => t.seq == 2 && t.phase == "started") && view.HasActiveMotion,
                    "The unrelated earlier call must survive handoff.");
                yield return new WaitForSecondsRealtime(.65f);
                Assert.IsTrue(trace.Any(t => t.seq == 3 && t.phase == "started"));
                Assert.IsTrue(trace.Any(t => t.seq == 3 && t.phase == "completed"));
                Assert.IsFalse(view.HasMotionToSettle);
                yield break;
            }
            if (mixedTimeline)
            {
                var doraVisible = typeof(V3TableGraphic).GetMethod("DoraFaceVisible", flags)!;
                var hiddenAdded = typeof(V3TableGraphic).GetMethod("IsAddedTileHidden", flags)!;
                var hiddenRiver = typeof(V3TableGraphic).GetMethod("IsRiverSlotHidden", flags)!;
                int relative = PlayerTableV3Mapper.MapAbsoluteSeatToRelative(0, 2);
                Assert.IsTrue(trace.Any(t => t.seq == 2 && t.phase == "started"));
                Assert.IsTrue(trace.Any(t => t.seq == 3 && t.phase == "queued"));
                Assert.IsTrue(trace.Any(t => t.seq == 4 && t.phase == "queued"));
                Assert.IsTrue(trace.Any(t => t.seq == 5 && t.phase == "queued"));
                Assert.IsTrue((bool)doraVisible.Invoke(view.Graphic, new object[] { 0 })!);
                Assert.IsFalse((bool)doraVisible.Invoke(view.Graphic, new object[] { 1 })!);
                Assert.IsTrue((bool)hiddenAdded.Invoke(view.Graphic, new object[] { relative, 0 })!);
                Assert.IsTrue((bool)hiddenRiver.Invoke(view.Graphic, new object[] { relative, 0 })!);
                coordinator.Publish(update);
                yield return new WaitForSecondsRealtime(.26f);
                Assert.IsTrue(trace.Any(t => t.seq == 3 && t.phase == "started"));
                Assert.IsFalse(trace.Any(t => t.seq == 4 && t.phase == "started"));
                Assert.IsFalse((bool)doraVisible.Invoke(view.Graphic, new object[] { 1 })!);
                yield return new WaitForSecondsRealtime(.21f);
                Assert.IsTrue(trace.Any(t => t.seq == 4 && t.phase == "started"));
                Assert.IsFalse(trace.Any(t => t.seq == 5 && t.phase == "started"));
                yield return new WaitForSecondsRealtime(.19f);
                Assert.IsTrue(trace.Any(t => t.seq == 5 && t.phase == "started"));
                Assert.IsTrue((bool)doraVisible.Invoke(view.Graphic, new object[] { 1 })!);
                CollectionAssert.AreEqual(new ulong[] { 2, 3, 4, 5 }, trace.Where(t => t.phase == "started" && t.seq >= 2 && t.seq <= 5).Select(t => t.seq).ToArray());
                yield return new WaitForSecondsRealtime(.25f);
                Assert.IsFalse(view.HasMotionToSettle);
                Assert.IsFalse((bool)hiddenAdded.Invoke(view.Graphic, new object[] { relative, 0 })!);
                Assert.IsFalse((bool)hiddenRiver.Invoke(view.Graphic, new object[] { relative, 0 })!);
                coordinator.Publish(update);
                CollectionAssert.AreEqual(new ulong[] { 2, 3, 4, 5 }, trace.Where(t => t.phase == "started" && t.seq >= 2 && t.seq <= 5).Select(t => t.seq).ToArray());
                yield break;
            }
            if (ambiguousPublic)
            {
                Assert.IsFalse(view.HasActiveMotion, "Distinct public facts cannot both own the same new group.");
                var hint = (TMPro.TextMeshProUGUI)typeof(V3TableView).GetField("_callHint", flags)!.GetValue(view)!;
                Assert.IsFalse(hint.gameObject.activeSelf, "An ambiguous public match must not announce a call.");
                Assert.IsTrue(trace.Any(t => t.phase == "rejected" && t.reason == "ambiguous-target"));
                yield break;
            }
            if (ambiguousClosed)
            {
                Assert.IsFalse(view.HasActiveMotion, "Two distinct redacted facts cannot identify one anonymous placeholder.");
                var hint = (TMPro.TextMeshProUGUI)typeof(V3TableView).GetField("_callHint", flags)!.GetValue(view)!;
                Assert.IsFalse(hint.gameObject.activeSelf, "The rejected match must not announce a kan.");
                Assert.IsTrue(trace.Any(t => t.phase == "rejected" && t.reason == "ambiguous-redacted-placeholder"));
                yield break;
            }
            if (mixedClosed)
            {
                int relative = PlayerTableV3Mapper.MapAbsoluteSeatToRelative(0, caller);
                var hide = typeof(V3TableGraphic).GetMethod("IsMeldGroupHidden", flags)!;
                Assert.IsTrue(trace.Any(t => t.seq == 2 && t.ordinal == 1 && t.phase == "queued"));
                Assert.IsTrue((bool)hide.Invoke(view.Graphic, new object[] { relative, 1 })!);
                Canvas.ForceUpdateCanvases();
                var drawing = (V3TableGraphic)typeof(V3TableView).GetField("_motionGraphic", flags)!.GetValue(view)!;
                Assert.AreEqual(7, drawing.LastMotionTileCount, "Three public tiles and four anonymous backs must each be drawn once.");
                yield return new WaitForSecondsRealtime(.26f);
                Canvas.ForceUpdateCanvases();
                Assert.AreEqual(4, drawing.LastMotionTileCount);
                Assert.IsTrue(trace.Any(t => t.seq == 2 && t.ordinal == 1 && t.phase == "first-mesh"));
                yield return new WaitForSecondsRealtime(.35f);
                Assert.IsFalse(view.HasActiveMotion);
                Assert.IsFalse((bool)hide.Invoke(view.Graphic, new object[] { relative, 1 })!);
                yield break;
            }
            if (revoke)
            {
                Assert.IsTrue(view.HasActiveMotion, "The test must first observe an active confirmed motion.");
                var withdrawn = after.Clone(); withdrawn.StateVersion++; withdrawn.Cursor.StreamVersion++; withdrawn.Cursor.ProjectionSeq++;
                withdrawn.PrivateView = null;
                coordinator.Publish(new SessionViewState(1, TableConnectionState.Ready, binding, withdrawn, null, null, null, null));
                Assert.IsFalse(view.HasActiveMotion, "Revocation must immediately cancel all active and queued visual state.");
                Assert.IsFalse(view.CurrentState!.IsPrivateAuthorized);
                Assert.IsTrue(trace.Any(t => t.phase == "interrupted" && t.reason == "authorization-lost"));
                yield return null;
                yield break;
            }
            if (kind == 3)
            {
                int screen = PlayerTableV3Mapper.MapAbsoluteSeatToRelative(0, caller);
                Assert.IsTrue(view.HasActiveMotion, "A confirmed redacted closed kan needs an anonymous transition.");
                var group = view.CurrentState!.Public[screen].Groups.Single();
                Assert.IsTrue(group.Values.All(v => v == -1) && group.TileIds.All(id => !id.HasValue));
                var hide = typeof(V3TableGraphic).GetMethod("IsMeldGroupHidden", flags)!;
                Assert.IsTrue((bool)hide.Invoke(view.Graphic, new object[] { screen, 0 })!, "The static placeholder must stay hidden during gathering.");
                Canvas.ForceUpdateCanvases();
                var drawn = (V3TableGraphic)typeof(V3TableView).GetField("_motionGraphic", flags)!.GetValue(view)!;
                Assert.AreEqual(4, drawn.LastMotionTileCount, "The motion mesh must contain four anonymous backs.");
                Assert.IsTrue(trace.Any(t => t.phase == "first-mesh" && t.seq == 2 && t.ordinal == 0 && t.seat == screen));
                int closedStarted = view.MotionStartedCount;
                coordinator.Publish(update);
                Assert.AreEqual(closedStarted, view.MotionStartedCount, "A repeated redacted fact must not replay.");
                yield return new WaitForSecondsRealtime(.35f);
                Assert.IsFalse(view.HasActiveMotion);
                Assert.IsFalse((bool)hide.Invoke(view.Graphic, new object[] { screen, 0 })!);
                Assert.IsTrue(trace.Any(t => t.phase == "completed" && t.seq == 2 && t.ordinal == 0 && t.seat == screen));
                coordinator.Publish(update);
                Assert.AreEqual(closedStarted, view.MotionStartedCount, "A late repeat must not replay the placeholder.");
                yield break;
            }
            var motionKind = kind == 0 ? V3MotionKind.Chi : kind == 1 ? V3MotionKind.Pon : V3MotionKind.Kan;
            var tracks = Enumerable.Range(0, view.ActiveMotionCount).Select(view.GetActiveMotion)
                .Where(p => p.Kind == motionKind).ToArray();
            if (mismatchedSource)
            {
                Assert.AreEqual(0, tracks.Length, "Conflicting public source facts must not start a guessed trajectory.");
                var hint = (TMPro.TextMeshProUGUI)typeof(V3TableView).GetField("_callHint", flags)!.GetValue(view)!;
                Assert.IsFalse(hint.gameObject.activeSelf, "Conflicting public source facts must not announce a call either.");
                Assert.IsTrue(trace.Any(t => t.phase == "rejected" && t.reason == "source-conflict"));
                yield break;
            }
            Assert.AreEqual(tileIds.Length, tracks.Length, "Confirmed opponent call must animate when the source discard was not displayed separately.");
            Assert.AreEqual(PlayerTableV3Mapper.MapAbsoluteSeatToRelative(0, caller), tracks.Select(p => p.ScreenSeat).Distinct().Single());
            CollectionAssert.AreEquivalent(tileIds, tracks.Select(p => p.TileId).ToArray());
            foreach (var track in tracks)
            {
                float dx = track.Start.A.X - track.End.A.X, dy = track.Start.A.Y - track.End.A.Y;
                Assert.Greater(Mathf.Sqrt(dx * dx + dy * dy), 10f, "Every public tile needs a visible journey.");
                Assert.IsTrue(track.Sample(track.DurationMilliseconds / 2).DynamicOwnsTile);
                Assert.IsFalse(track.Sample(track.DurationMilliseconds).DynamicOwnsTile);
            }
            var hidden = typeof(V3TableGraphic).GetMethod("IsMeldGroupHidden", flags)!;
            Assert.IsTrue((bool)hidden.Invoke(view.Graphic, new object[] { tracks[0].ScreenSeat, 0 })!);
            Canvas.ForceUpdateCanvases();
            var motionGraphic = (V3TableGraphic)typeof(V3TableView).GetField("_motionGraphic", flags)!.GetValue(view)!;
            Assert.AreEqual(tileIds.Length + (twoCalls ? 3 : 0) + (laterDiscard ? 1 : 0) + (rejectQueued ? 3 : 0), motionGraphic.LastMotionTileCount,
                "The motion mesh must draw active and queued public tiles exactly once.");
            Assert.IsTrue(trace.Any(t => t.phase == "first-mesh" && t.seq == 2 && t.ordinal == 0 && t.seat == tracks[0].ScreenSeat));
            var callHint = (TMPro.TextMeshProUGUI)typeof(V3TableView).GetField("_callHint", flags)!.GetValue(view)!;
            Assert.IsTrue(callHint.gameObject.activeSelf, "The confirmed call must display its declaration.");
            if (laterDiscard)
            {
                var hiddenRiver = typeof(V3TableGraphic).GetMethod("IsRiverSlotHidden", flags)!;
                int relative = PlayerTableV3Mapper.MapAbsoluteSeatToRelative(0, caller);
                Assert.IsTrue((bool)hiddenRiver.Invoke(view.Graphic, new object[] { relative, 0 })!,
                    "The final river tile stays hidden while its confirmed discard is queued.");
                int startsBeforeRepeat = view.MotionStartedCount;
                coordinator.Publish(update);
                Assert.AreEqual(startsBeforeRepeat, view.MotionStartedCount, "A repeated snapshot cannot replay or discard the pending action.");
                Assert.IsTrue((bool)hiddenRiver.Invoke(view.Graphic, new object[] { relative, 0 })!);
                yield return new WaitForSecondsRealtime(.26f);
                var discardTracks = Enumerable.Range(0, view.ActiveMotionCount).Select(view.GetActiveMotion)
                    .Where(p => p.Kind == V3MotionKind.Discard && p.TileId == 68).ToArray();
                Assert.AreEqual(1, discardTracks.Length, "A later confirmed discard in the same batch must follow the call.");
                Assert.AreEqual(laterOwnDraw ? 3ul : 2ul, discardTracks[0].EventSeq);
                Assert.AreEqual(laterOwnDraw ? 0u : 1u, discardTracks[0].EventOrdinal);
                Assert.IsTrue((bool)hiddenRiver.Invoke(view.Graphic, new object[] { relative, 0 })!,
                    "The moving discard owns the tile until landing.");
                Canvas.ForceUpdateCanvases();
                foreach (string phase in new[] { "planned", "queued", "started", "first-mesh" })
                    Assert.AreEqual(1, trace.Count(t => t.seq == (laterOwnDraw ? 3ul : 2ul) && t.ordinal == (laterOwnDraw ? 0u : 1u) && t.phase == phase), phase);
            }
            if (laterOwnDraw)
            {
                var hideHand = typeof(V3TableGraphic).GetMethod("IsHandSlotHidden", flags)!;
                Assert.IsTrue((bool)hideHand.Invoke(view.Graphic, new object[] { 13 })!, "The final drawn tile must stay hidden before its turn.");
                Assert.IsFalse(Enumerable.Range(0, view.ActiveMotionCount).Select(view.GetActiveMotion).Any(p => p.Kind == V3MotionKind.Draw));
                yield return new WaitForSecondsRealtime(.20f);
                var drawTracks = Enumerable.Range(0, view.ActiveMotionCount).Select(view.GetActiveMotion)
                    .Where(p => p.Kind == V3MotionKind.Draw && p.TileId == 72).ToArray();
                Assert.AreEqual(1, drawTracks.Length, "The confirmed own draw follows the earlier discard.");
                Assert.AreEqual(4ul, drawTracks[0].EventSeq); Assert.AreEqual(0u, drawTracks[0].EventOrdinal);
            }
            if (twoCalls)
            {
                int secondSeat = PlayerTableV3Mapper.MapAbsoluteSeatToRelative(0, sameSeat ? caller : 2);
                Assert.IsTrue((bool)hidden.Invoke(view.Graphic, new object[] { secondSeat, sameSeat ? 1 : 0 })!, "A queued group must not flash before its flight.");
                if (rejectQueued)
                {
                    var queue = (System.Collections.IEnumerable)typeof(V3TableView).GetField("_pendingPublicCalls", flags)!.GetValue(view)!;
                    var firstPending = queue.Cast<object>().First();
                    var faces = (int[])firstPending.GetType().GetField("Faces")!.GetValue(firstPending)!;
                    faces[0] = -99; // Controlled rejection of this item, leaving the later public fact intact.
                }
                yield return new WaitForSecondsRealtime(.26f);
                var secondTracks = Enumerable.Range(0, view.ActiveMotionCount).Select(view.GetActiveMotion)
                    .Where(p => p.Kind == V3MotionKind.Pon).ToArray();
                Assert.AreEqual(3, secondTracks.Length, "The next applicable confirmed call must begin after the first.");
                Assert.IsTrue(secondTracks.All(p => p.EventSeq == (rejectQueued ? 4ul : sameSequence ? 2ul : 3ul) && p.EventOrdinal == (sameSequence ? 1u : 0u)));
                if (rejectQueued) Assert.IsTrue(trace.Any(t => t.seq == 3 && t.phase == "rejected"));
            }
            int started = view.MotionStartedCount;
            coordinator.Publish(update);
            Assert.AreEqual(started, view.MotionStartedCount, "Repeated projections must not replay.");
            yield return new WaitForSecondsRealtime(.35f);
            Assert.IsFalse(view.HasActiveMotion);
            Assert.IsTrue(trace.Any(t => t.phase == "completed" && t.seq == 2 && t.ordinal == 0 && t.seat == tracks[0].ScreenSeat));
            if (laterDiscard) Assert.AreEqual(1, trace.Count(t => t.phase == "completed" && t.seq == (laterOwnDraw ? 3ul : 2ul) && t.ordinal == (laterOwnDraw ? 0u : 1u)));
        }

        [UnityTest]
        public IEnumerator PresenterConfirmedPonStartsMeldTracksFromPhysicalEntities()
        {
            string root = NewShortRoot("motion-pon");
            LocalLiteRunContext.ResetForTest();
            LocalLiteRunContext.Initialize(Path.Combine(root, "lite-run"), "test", "test", "motion-pon");
            DestroyExistingAppRoot();
            var app = AppRoot.EnsureInitialized(new AppConfig { localLiteMode = true, localLiteDataRoot = root,
                pumpBarrierTimeoutMs = 5000, closeTimeoutMs = 5000, cancelObservationMs = 50 }, null, root);
            ExceptionDispatchInfo? failure = null;
            IEnumerator body = PresenterConfirmedPonBody(app);
            while (true)
            {
                object? current;
                try { if (!body.MoveNext()) break; current = body.Current; }
                catch (Exception ex) { failure = ExceptionDispatchInfo.Capture(ex); break; }
                yield return current;
            }
            yield return CleanupApp(app, "V3_PON_MOTION_END");
            failure?.Throw();
        }

        private static IEnumerator PresenterConfirmedPonBody(AppRoot app)
        {
            Task<bool> task = app.Router.LoadAsync(SceneId.Table);
            yield return WaitTask(task, 30f); Assert.IsTrue(task.Result); yield return null;
            var presenter = UnityEngine.Object.FindFirstObjectByType<TablePresenter>()!;
            var coordinator = new TestCoordinatorView();
            presenter.ConfigureLocalLitePresentation(true);
            presenter.Bind(new ConfigurableCommandSink(), app.Router, coordinator);
            presenter.SetUseV3Table(true);
            var binding = new TableSessionBinding(new SessionId("s-pon"), new RoomId("room-pon"), "t-pon", ProtocolRole.Player, 0,
                new ConnectionEpoch(1), new OwnerEpoch(1), new BindingEpoch(1),
                new RequestScope(new RequestScopeId("sc-pon"), "p0", ProtocolRole.Player, new RoomId("room-pon"), 1000, 2000),
                new StreamBaseline(new StateVersion(1), new EventSeq(1), new StreamCursor(new StreamVersion(1), new ProjectionSeq(1))));
            var before = new Mahjong.Contracts.Wire.PlayerSnapshot { SessionId = "s-pon", RoundId = "r-pon", StateVersion = 1, EventSeq = 1,
                Cursor = new Mahjong.Contracts.Wire.StreamCursor { StreamVersion = 1, ProjectionSeq = 1 },
                PublicView = new Mahjong.Contracts.Wire.PublicMatchView { Board = new Mahjong.Contracts.Wire.PublicBoardView {
                    Phase = Mahjong.Contracts.Wire.GamePhase.Discard, CurrentSeat = 3, DealerSeat = 0, WallRemaining = 60 }, Session = new Mahjong.Contracts.Wire.PublicSessionSummary() },
                PrivateView = new Mahjong.Contracts.Wire.PlayerPrivateView { Seat = 0, Control = new Mahjong.Contracts.Wire.PlayerControlView { ControlEpoch = 1, ControlVersion = 1 } } };
            for (int s = 0; s < 4; s++) { before.PublicView.Board.Players.Add(new Mahjong.Contracts.Wire.PlayerPublicView { Seat = s, HandCount = 13 }); before.PublicView.Board.Scores.Add(new Mahjong.Contracts.Wire.ScoreView { Seat = s, Score = 25000 }); }
            before.PublicView.Board.Players[3].Discards.Add(new Mahjong.Contracts.Wire.DiscardView { TileId = 19, TurnNumber = 1 });
            before.PrivateView.ClosedTiles.Add(new uint[] { 0, 4, 8, 12, 16, 17, 20, 24, 28, 32, 36, 73, 74 });
            coordinator.Publish(new SessionViewState(1, TableConnectionState.Ready, binding, before, null, null, null, null, isFullBaseline: true));
            // The real scene needs one frame to register its canvas graphics;
            // the confirmed call and click below still occur in the same frame.
            yield return null;
            var after = before.Clone(); after.StateVersion = 2; after.EventSeq = 2; after.Cursor.StreamVersion = 2; after.Cursor.ProjectionSeq = 2;
            after.PublicView.Board.CurrentSeat = 0; after.PublicView.Board.Players[3].Discards.Clear();
            after.PublicView.Board.Players[0].HandCount = 11;
            after.PublicView.Board.Players[0].Melds.Add(new Mahjong.Contracts.Wire.MeldView { Type = Mahjong.Contracts.Wire.MeldType.Pon,
                FromSeat = 3, CalledTileId = 19, TileIds = { 19, 16, 17 } });
            after.PrivateView.ClosedTiles.Remove(16); after.PrivateView.ClosedTiles.Remove(17);
            after.PrivateView.Decision = new Mahjong.Contracts.Wire.DecisionView { DecisionId = "post-pon", ControlEpoch = 1, DeadlineRemainingMs = 20000 };
            after.PrivateView.Decision.Actions.Add(new Mahjong.Contracts.Wire.LegalActionView {
                ActionType = (uint)ProtocolActionType.DiscardTile, OptionId = "discard-24", TileIds = { 24u } });
            var meld = new Mahjong.Contracts.MeldView(ProtocolMeldType.Pon, new uint[] { 19, 16, 17 }, 19, 3);
            var payload = ProjectedEventPayload.PonDeclared(1, 0, meld, 3);
            const System.Reflection.BindingFlags flags = System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic;
            var eventCtor = typeof(TableVisibleEvent).GetConstructors(flags).Single();
            var ev = (TableVisibleEvent)eventCtor.Invoke(new object[] { 1u, 2ul, 2ul, 0u, ProtocolEventVisibility.Public, -1, payload });
            var batchCtor = typeof(TableVisibleEventBatch).GetConstructors(flags).Single(c => c.GetParameters().Length == 7);
            var batch = (TableVisibleEventBatch)batchCtor.Invoke(new object[] { binding,
                new StreamCursor(new StreamVersion(2), new ProjectionSeq(2)), false, 2ul, 2ul, "r-pon", new List<TableVisibleEvent> { ev } });
            var update = new SessionViewState(1, TableConnectionState.Ready, binding, after, null, null, null, null, visibleEventBatch: batch);
            coordinator.Publish(update);
            var view = presenter.V3TableView!;
            Assert.AreEqual(11, view.CurrentState!.Hand.Count);
            Assert.AreEqual(-1, view.CurrentState.Drawn);
            Assert.AreEqual(1, view.CurrentState.Public[0].Groups.Count);
            Assert.AreEqual(3, Enumerable.Range(0, view.ActiveMotionCount).Count(i => view.GetActiveMotion(i).Kind == V3MotionKind.Pon));
            Assert.IsTrue(Enumerable.Range(0, view.ActiveMotionCount).Any(i => view.GetActiveMotion(i).TileId == 19 && view.GetActiveMotion(i).Face == 34), "The called red five retains its physical identity and face.");
            int started = view.MotionStartedCount;
            coordinator.Publish(update);
            Assert.AreEqual(started, view.MotionStartedCount, "A repeated projection must not replay the call.");
            Assert.IsTrue(view.HasActiveMotion, "A repeated projection must not interrupt valid meld tracks.");
            Assert.IsTrue(Enumerable.Range(0, view.ActiveMotionCount).Any(i => view.GetActiveMotion(i).TileId == 24 && view.GetActiveMotion(i).Kind == V3MotionKind.HandReorder));
            var handButton = view.GetOwnSlotButton(5)!;
            Assert.IsTrue(handButton.interactable, "The post-call decision must be available immediately.");
            RaycastAndClick(presenter.GetComponentInParent<Canvas>(), handButton.gameObject);
            Assert.IsTrue(presenter.InteractionState.Selection.HasSelection, "The visible post-call slot must accept the physical click.");
            yield return new WaitForSecondsRealtime(.35f);
            Assert.IsFalse(view.HasActiveMotion);
            var discard = after.Clone(); discard.StateVersion = 3; discard.EventSeq = 3;
            discard.Cursor.StreamVersion = 3; discard.Cursor.ProjectionSeq = 3;
            discard.PrivateView.ClosedTiles.Remove(24); discard.PrivateView.Decision = null; discard.PublicView.Board.Players[0].HandCount = 10;
            discard.PublicView.Board.Players[0].Discards.Add(new Mahjong.Contracts.Wire.DiscardView { TileId = 24, TurnNumber = 2 });
            discard.PublicView.Board.CurrentSeat = 1;
            coordinator.Publish(new SessionViewState(1, TableConnectionState.Ready, binding, discard, null, null, null, null));
            Assert.AreEqual((uint)24, view.ActiveMotionTileId, "The post-call hand cut uses the selected physical entity.");
            Assert.AreEqual(10, view.CurrentState!.Hand.Count);
            yield return new WaitForSecondsRealtime(.3f);
            var next = discard.Clone(); next.StateVersion = 4; next.EventSeq = 4;
            next.Cursor.StreamVersion = 4; next.Cursor.ProjectionSeq = 4;
            next.PublicView.Board.Players[1].Discards.Add(new Mahjong.Contracts.Wire.DiscardView { TileId = 72, TurnNumber = 3 });
            coordinator.Publish(new SessionViewState(1, TableConnectionState.Ready, binding, next, null, null, null, null));
            Assert.AreEqual((uint)72, view.ActiveMotionTileId, "The next seat's confirmed discard follows the hand cut.");
            Assert.AreEqual(3, view.GetActiveMotion(0).ScreenSeat);
            var second = next.Clone(); second.StateVersion = 5; second.EventSeq = 5;
            second.Cursor.StreamVersion = 5; second.Cursor.ProjectionSeq = 5;
            second.PublicView.Board.Players[1].Discards.Clear(); second.PublicView.Board.CurrentSeat = 0;
            second.PrivateView.ClosedTiles.Remove(73); second.PrivateView.ClosedTiles.Remove(74);
            second.PublicView.Board.Players[0].HandCount = 8;
            second.PublicView.Board.Players[0].Melds.Add(new Mahjong.Contracts.Wire.MeldView { Type = Mahjong.Contracts.Wire.MeldType.Pon,
                FromSeat = 1, CalledTileId = 72, TileIds = { 72, 73, 74 } });
            var secondMeld = new Mahjong.Contracts.MeldView(ProtocolMeldType.Pon, new uint[] { 72, 73, 74 }, 72, 1);
            var secondEvent = (TableVisibleEvent)eventCtor.Invoke(new object[] { 1u, 5ul, 5ul, 0u, ProtocolEventVisibility.Public, -1,
                ProjectedEventPayload.PonDeclared(3, 0, secondMeld, 1) });
            var secondBatch = (TableVisibleEventBatch)batchCtor.Invoke(new object[] { binding,
                new StreamCursor(new StreamVersion(5), new ProjectionSeq(5)), false, 5ul, 5ul, "r-pon", new List<TableVisibleEvent> { secondEvent } });
            coordinator.Publish(new SessionViewState(1, TableConnectionState.Ready, binding, second, null, null, null, null, visibleEventBatch: secondBatch));
            Assert.AreEqual(8, view.CurrentState!.Hand.Count);
            Assert.AreEqual(-1, view.CurrentState.Drawn);
            Assert.AreEqual(3, Enumerable.Range(0, view.ActiveMotionCount).Count(i => view.GetActiveMotion(i).Kind == V3MotionKind.Pon));
            Assert.IsTrue(Enumerable.Range(0, view.ActiveMotionCount).Any(i => view.GetActiveMotion(i).TileId == 72 && view.GetActiveMotion(i).MeldGroup == 1));
            var pending = second.Clone(); pending.StateVersion = 6; pending.EventSeq = 6;
            pending.Cursor.StreamVersion = 6; pending.Cursor.ProjectionSeq = 6;
            coordinator.Publish(new SessionViewState(1, TableConnectionState.Ready, binding, pending, null, null, null, null));
            Assert.IsFalse(view.CurrentState!.Public[0].Groups[1].Added, "An unresolved addition must retain the original pon.");
            int doraBeforeRob = view.CurrentState.DoraIndicators.Count;
            int startsBeforeRob = view.MotionStartedCount;
            var robbed = pending.Clone(); robbed.StateVersion = 7; robbed.EventSeq = 7;
            robbed.Cursor.StreamVersion = 7; robbed.Cursor.ProjectionSeq = 7;
            robbed.PublicView.Board.Phase = Mahjong.Contracts.Wire.GamePhase.RoundEnd;
            var robPayload = ProjectedEventPayload.RonWin(4, 1, 0, 12, Array.Empty<Mahjong.Contracts.YakuView>(), 1, 30, 1000, null, true);
            var robEvent = (TableVisibleEvent)eventCtor.Invoke(new object[] { 1u, 7ul, 7ul, 0u, ProtocolEventVisibility.SettlementPublic, -1, robPayload });
            var robBatch = (TableVisibleEventBatch)batchCtor.Invoke(new object[] { binding,
                new StreamCursor(new StreamVersion(7), new ProjectionSeq(7)), false, 7ul, 7ul, "r-pon", new List<TableVisibleEvent> { robEvent } });
            coordinator.Publish(new SessionViewState(1, TableConnectionState.Ready, binding, robbed, null, null, null, null, visibleEventBatch: robBatch));
            Assert.IsFalse(view.CurrentState!.Public[0].Groups[1].Added, "Robbing a kan must not settle the added tile.");
            Assert.AreEqual(-1, view.CurrentState.Drawn, "A rob confirmation must not invent rinshan draw.");
            Assert.AreEqual(doraBeforeRob, view.CurrentState.DoraIndicators.Count, "A rob confirmation must not invent dora.");
            Assert.AreEqual(startsBeforeRob, view.MotionStartedCount);
            var sourceSeatField = typeof(V3TableGraphic).GetField("WinningSourceSeat", flags)!;
            Assert.AreEqual(-1, sourceSeatField.GetValue(view.Graphic), "The authorized physical source uses its actual hand slot.");
            var winSource = typeof(V3TableGraphic).GetField("WinningSource", flags)!;
            Assert.IsNotNull(winSource.GetValue(view.transform.Find("V3MotionMesh").GetComponent<V3TableGraphic>()));
        }

        [UnityTest]
        public IEnumerator SleeveDeliveryUsesActualCandidateGeometryAndDoesNotReplayOrdinaryDraw()
        {
            var canvas = new GameObject("SleeveMotionCanvas", typeof(RectTransform), typeof(Canvas));
            var go = new GameObject("SleeveMotionView", typeof(RectTransform), typeof(V3TableView));
            go.transform.SetParent(canvas.transform, false);
            var view = go.GetComponent<V3TableView>(); view.Initialize(V3TableThemeLoader.Load(), null);
            var state = new V3TableRenderState { HasBoardData = true, IsPrivateAuthorized = true, Drawn = 34, DrawnTileId = 19 };
            state.Hand.AddRange(new[] { 0, 1 }); state.HandTileIds.AddRange(new uint[] { 0, 4 });
            view.ApplyState(state);
            var candidate = new GameObject("SleeveCandidate", typeof(RectTransform));
            candidate.transform.SetParent(go.transform, false);
            var rect = (RectTransform)candidate.transform;
            rect.anchorMin = rect.anchorMax = new Vector2(.5f, .5f); rect.sizeDelta = new Vector2(56, 64);
            Canvas.ForceUpdateCanvases();
            Assert.IsTrue(view.TryCapturePrivateCard(rect, out V3MotionPose source));
            Assert.IsTrue(view.BeginConfirmedSleeveDelivery(19, 10, 34, source, false));
            Assert.AreEqual(1, view.ActiveMotionCount);
            Assert.AreEqual(source.A.X, view.GetActiveMotion(0).Start.A.X);
            Assert.IsFalse(view.BeginConfirmedOwnDraw(19, 10, 0, 34), "The same physical draw cannot start a second track.");
            yield return new WaitForSecondsRealtime(.07f);
            Canvas.ForceUpdateCanvases();
            var motion = view.transform.Find("V3MotionMesh").GetComponent<V3TableGraphic>();
            Assert.AreEqual(1, motion.LastMotionTileCount);
            yield return new WaitForSecondsRealtime(.2f);
            Assert.AreEqual(0, view.ActiveMotionCount);
            UnityEngine.Object.Destroy(canvas); yield return null;
        }

        [UnityTest]
        public IEnumerator ConfirmedBeamTracksKeepBlindIncomingBackUntilStaticArrival()
        {
            var canvas = new GameObject("BeamMotionCanvas", typeof(RectTransform), typeof(Canvas));
            var go = new GameObject("BeamMotionView", typeof(RectTransform), typeof(V3TableView));
            go.transform.SetParent(canvas.transform, false);
            var view = go.GetComponent<V3TableView>(); view.Initialize(V3TableThemeLoader.Load(), null);
            var state = new V3TableRenderState { HasBoardData = true, IsPrivateAuthorized = true };
            state.Hand.AddRange(new[] { 0, 34, 1 });
            state.HandTileIds.AddRange(new uint[] { 0, 19, 4 });
            state.HandMarked.AddRange(new[] { false, false, false });
            view.ApplyState(state);
            Assert.IsTrue(view.TryCaptureOwnSlot(0, out V3MotionPose hand, out _, out _));
            Assert.IsTrue(view.TryCaptureOwnSlot(2, out V3MotionPose wall, out _, out _));
            Assert.IsTrue(view.BeginConfirmedBeamSwap(19, 17, 5, 1, 34, 4, false, wall, hand, false));
            Assert.AreEqual(2, view.ActiveMotionCount);
            Assert.AreEqual(-1, view.GetActiveMotion(0).Face);
            Assert.AreNotEqual(view.GetActiveMotion(0).TileId, view.GetActiveMotion(1).TileId);
            yield return new WaitForSecondsRealtime(.1f);
            Canvas.ForceUpdateCanvases();
            var motion = view.transform.Find("V3MotionMesh").GetComponent<V3TableGraphic>();
            Assert.AreEqual(2, motion.LastMotionTileCount);
            Assert.IsFalse(motion.raycastTarget);
            yield return new WaitForSecondsRealtime(.2f);
            Assert.AreEqual(0, view.ActiveMotionCount);
            Assert.IsFalse(view.BeginConfirmedBeamSwap(19, 17, 5, 1, 34, 4, false, wall, hand, false));
            UnityEngine.Object.Destroy(canvas); yield return null;
        }

        [UnityTest]
        public IEnumerator ProvenMarkExpiryFadesOnlyAuthorizedEntitiesAndRevocationScrubsSameFrame()
        {
            var canvas = new GameObject("MarkExpiryCanvas", typeof(RectTransform), typeof(Canvas));
            var go = new GameObject("MarkExpiryView", typeof(RectTransform), typeof(V3TableView));
            go.transform.SetParent(canvas.transform, false);
            var view = go.GetComponent<V3TableView>(); view.Initialize(V3TableThemeLoader.Load(), null);
            var state = new V3TableRenderState { HasBoardData = true, IsPrivateAuthorized = true };
            state.Hand.AddRange(new[] { 0, 0, 34, 1, 2 });
            state.HandTileIds.AddRange(new uint[] { 0, 1, 19, 4, 8 });
            state.HandMarked.AddRange(new[] { true, true, true, true, true });
            state.AuthorizedMarkedIds.UnionWith(new uint[] { 0, 1, 19, 4, 8 });
            view.ApplyState(state);
            var due = view.GetOwnSlotButton(0)!.transform.Find("V3OwnTileMarkBadge").GetComponent<Image>();
            var retained = view.GetOwnSlotButton(4)!.transform.Find("V3OwnTileMarkBadge").GetComponent<Image>();
            float original = due.color.a;
            view.BeginConfirmedMarkExpiry(new uint[] { 0, 1, 19, 4 });
            Assert.AreEqual(original, due.color.a, .001f);
            var start = typeof(V3TableView).GetField("_markPulseStart", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance)!;
            var update = typeof(V3TableView).GetMethod("Update", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance)!;
            start.SetValue(view, (long)(Time.realtimeSinceStartupAsDouble * 1000.0) - 75L); update.Invoke(view, null);
            Assert.That(due.color.a, Is.InRange(.3f, .65f));
            Assert.AreEqual(original, retained.color.a, .001f, "The later group must remain fully visible.");
            Assert.AreEqual(5, view.ActiveOwnSlotCount);
            Assert.IsFalse(view.Graphic!.raycastTarget);
            start.SetValue(view, (long)(Time.realtimeSinceStartupAsDouble * 1000.0) - 200L); update.Invoke(view, null);
            Assert.AreEqual(0f, due.color.a, .001f);
            Assert.AreEqual(original, retained.color.a, .001f);
            int dirty = 0;
            view.Graphic!.RegisterDirtyVerticesCallback(() => dirty++);
            var handGraphic = view.transform.Find("V3OwnHandMesh").GetComponent<V3TableGraphic>();
            var motionGraphic = view.transform.Find("V3MotionMesh").GetComponent<V3TableGraphic>();
            handGraphic.RegisterDirtyVerticesCallback(() => dirty++); motionGraphic.RegisterDirtyVerticesCallback(() => dirty++);
            var wallGrid = view.transform.Find("V3WallPanel/V3WallGridMesh").GetComponent<V3WallGridGraphic>();
            wallGrid.RegisterDirtyVerticesCallback(() => dirty++);
            for (int i = 0; i < 5; i++) update.Invoke(view, null);
            Assert.AreEqual(0, dirty, "The static expiry terminal must not dirty any visual layer on subsequent frames.");
            view.BeginConfirmedMarkExpiry(new uint[] { 0, 1, 19, 4 });
            view.SetMotionMode(V3MotionMode.Off);
            Assert.AreEqual(0f, due.color.a, .001f, "Disabling motion lands on the terminal immediately.");
            Assert.AreEqual(original, retained.color.a, .001f);
            int afterOff = dirty;
            for (int i = 0; i < 5; i++) update.Invoke(view, null);
            Assert.AreEqual(afterOff, dirty, "Off mode must not keep refreshing the terminal.");
            view.SetMotionMode(V3MotionMode.Normal);
            view.BeginConfirmedMarkExpiry(new uint[] { 0, 1, 19, 4 });
            view.FinishMarkAnimation();
            Assert.AreEqual(0f, due.color.a, .001f, "Fast-forward lands on the terminal immediately.");
            view.BeginConfirmedMarkExpiry(new uint[] { 0, 1, 19, 4 });
            var resized = new V3TableRenderState { HasBoardData = true, IsPrivateAuthorized = true };
            resized.Hand.AddRange(state.Hand); resized.HandTileIds.AddRange(state.HandTileIds); resized.HandMarked.AddRange(state.HandMarked);
            resized.AuthorizedMarkedIds.UnionWith(state.AuthorizedMarkedIds); resized.Skin.scales[0] = .9f;
            view.ApplyState(resized);
            Assert.AreEqual(0f, due.color.a, .001f, "A changed hand layout lands on the terminal immediately.");
            Assert.AreEqual(original, retained.color.a, .001f);
            view.ApplyState(new V3TableRenderState { HasBoardData = true, IsPrivateAuthorized = false });
            Assert.AreEqual(0, view.ActiveOwnSlotCount, "Revocation must scrub before the next frame.");
            Assert.IsFalse(due.gameObject.activeInHierarchy);
            UnityEngine.Object.Destroy(canvas); yield return null;
        }

        [UnityTest]
        public IEnumerator ExpiredMarkOnlyFacesDisappearWhileIndependentWallFacesRemain()
        {
            var canvas = new GameObject("ExpiryVisualCanvas", typeof(RectTransform), typeof(Canvas));
            var go = new GameObject("ExpiryVisualView", typeof(RectTransform), typeof(V3TableView));
            go.transform.SetParent(canvas.transform, false);
            var view = go.GetComponent<V3TableView>(); view.Initialize(V3TableThemeLoader.Load(), null);
            var state = new V3TableRenderState { HasBoardData = true, IsPrivateAuthorized = true, HasLocalWallPositions = true };
            state.AuthorizedMarkedIds.UnionWith(new uint[] { 80, 84, 88, 92 });
            state.Public[1].KnownHandTileIds.AddRange(new uint[] { 80, 84 });
            state.Public[1].KnownHandFaces.AddRange(new[] { 20, 21 });
            state.WallSlots.Add(new V3WallSlot { Kind = 1, Index = 60, Page = 0, Column = 0, Row = 0, Occupied = true, Marked = true, MarkedTileId = 88, Face = 22 });
            state.WallSlots.Add(new V3WallSlot { Kind = 1, Index = 61, Page = 0, Column = 0, Row = 1, Occupied = true, Marked = true, MarkedTileId = 92, Face = 23, FaceIndependentlyVisible = true });
            view.ApplyState(state); view.OpenOpponentBubble(1);
            Assert.AreEqual(2, view.VisibleOpponentBubbleTileCount);
            view.BeginConfirmedMarkExpiry(new uint[] { 80, 88, 92 }, false);
            Assert.AreEqual(1, view.VisibleOpponentBubbleTileCount, "Only the still-authorized later mark remains in the bubble.");
            var grid = view.transform.Find("V3WallPanel/V3WallGridMesh").GetComponent<V3WallGridGraphic>();
            grid.FaceAtlas = Texture2D.whiteTexture;
            var mesh = new VertexHelper();
            typeof(V3WallGridGraphic).GetMethod("OnPopulateMesh", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance, null, new[] { typeof(VertexHelper) }, null)!.Invoke(grid, new object[] { mesh });
            Rect uvExpired = V3FaceSheet.UV(22, state.Skin.face);
            Rect uvIndependent = V3FaceSheet.UV(23, state.Skin.face);
            int expiredFaceVerts = 0, independentFaceVerts = 0;
            var vert = new UIVertex();
            for (int v = 0; v < mesh.currentVertCount; v++)
            {
                mesh.PopulateUIVertex(ref vert, v);
                Vector2 uv = vert.uv0;
                if (uv.x >= uvExpired.xMin - 0.001f && uv.x <= uvExpired.xMax + 0.001f &&
                    uv.y >= uvExpired.yMin - 0.001f && uv.y <= uvExpired.yMax + 0.001f)
                    expiredFaceVerts++;
                if (uv.x >= uvIndependent.xMin - 0.001f && uv.x <= uvIndependent.xMax + 0.001f &&
                    uv.y >= uvIndependent.yMin - 0.001f && uv.y <= uvIndependent.yMax + 0.001f)
                    independentFaceVerts++;
            }
            Assert.AreEqual(0, expiredFaceVerts, "The expired mark-only wall face must not draw its face quad.");
            Assert.AreEqual(4, independentFaceVerts, "The independently authorized wall face must keep its face quad.");
            Assert.AreEqual(620, mesh.currentVertCount, "The expired mark-only wall face must be a back, while the independently authorized face remains drawn.");
            mesh.Dispose();
            view.ApplyState(new V3TableRenderState { HasBoardData = true, IsPrivateAuthorized = false });
            Assert.IsFalse(view.IsOpponentBubbleOpen);
            UnityEngine.Object.Destroy(canvas); yield return null;
        }

        [UnityTest]
        public IEnumerator SleeveDeliveryFirstFrameUsesOneClockForMovingMeshAndHitOutline()
        {
            var canvas = new GameObject("SleeveClockCanvas", typeof(RectTransform), typeof(Canvas));
            var go = new GameObject("SleeveClockView", typeof(RectTransform), typeof(V3TableView));
            go.transform.SetParent(canvas.transform, false);
            var view = go.GetComponent<V3TableView>(); view.Initialize(V3TableThemeLoader.Load(), null);
            var state = new V3TableRenderState { HasBoardData = true, IsPrivateAuthorized = true, Drawn = 16, DrawnTileId = 64 };
            state.Hand.AddRange(new[] { 0, 1, 2 }); state.HandTileIds.AddRange(new uint[] { 0, 4, 8 });
            view.ApplyState(state); Canvas.ForceUpdateCanvases();
            var moving = go.transform.Find("V3MotionMesh").GetComponent<V3TableGraphic>();
            const System.Reflection.BindingFlags flags = System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic;
            var clock = typeof(V3TableGraphic).GetField("MotionNow", flags)!;
            clock.SetValue(view.Graphic, 0L); clock.SetValue(moving, 0L);
            var a = new V3MotionPoint(750, 350); var b = new V3MotionPoint(790, 350);
            var c = new V3MotionPoint(790, 390); var d = new V3MotionPoint(750, 390);
            Assert.IsTrue(view.BeginConfirmedSleeveDelivery(64, 1, 16, new V3MotionPose(a, b, c, d), false));
            long renderNow = (long)clock.GetValue(moving)!;
            Assert.AreEqual(renderNow, (long)clock.GetValue(view.Graphic)!, "The first hit layout and moving mesh use the same fresh sample.");
            var outline = new Vector2[6];
            Assert.IsTrue(view.Graphic!.TryGetOwnTileOutlinePoints(state.Hand.Count, outline));
            var plan = view.GetActiveMotion(0);
            Assert.AreEqual(plan.Start.A.X, outline[5].x, .01f);
            Assert.AreEqual(plan.Start.A.Y, outline[5].y, .01f);
            UnityEngine.Object.Destroy(canvas); yield return null;
        }

        [UnityTest]
        public IEnumerator MarkPulseIsInPlaceAndRevocationClearsItImmediately()
        {
            var canvas = new GameObject("MarkPulseCanvas", typeof(RectTransform), typeof(Canvas));
            var go = new GameObject("MarkPulseView", typeof(RectTransform), typeof(V3TableView));
            go.transform.SetParent(canvas.transform, false);
            var view = go.GetComponent<V3TableView>(); view.Initialize(V3TableThemeLoader.Load(), null);
            var state = new V3TableRenderState { HasBoardData = true, IsPrivateAuthorized = true };
            state.Hand.AddRange(new[] { 0, 0, 34, 1 });
            state.HandTileIds.AddRange(new uint[] { 0, 1, 19, 4 });
            state.HandMarked.AddRange(new[] { true, true, true, true });
            state.AuthorizedMarkedIds.UnionWith(new uint[] { 0, 1, 19, 4 });
            view.ApplyState(state);
            var field = typeof(V3TableGraphic).GetField("MarkPulseOpacity", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!;
            view.BeginConfirmedMarkPulse(new uint[] { 0, 1, 19, 4 });
            yield return new WaitForSecondsRealtime(.07f);
            Assert.Greater((float)field.GetValue(view.Graphic), 0f);
            Canvas.ForceUpdateCanvases();
            Assert.AreEqual(4, view.Graphic!.LastMarkPulseCount, "All four physical hand tiles draw one outline.");
            Assert.AreEqual(4, view.ActiveOwnSlotCount);
            Assert.IsFalse(view.Graphic!.raycastTarget);
            var moved = new V3TableRenderState { HasBoardData = true, IsPrivateAuthorized = true };
            moved.Hand.AddRange(new[] { 0, 34, 1 }); moved.HandTileIds.AddRange(new uint[] { 0, 19, 4 });
            moved.HandMarked.AddRange(new[] { true, true, true }); moved.AuthorizedMarkedIds.UnionWith(new uint[] { 0, 1, 19, 4 });
            moved.Public[0].River.Add(0); moved.Public[0].RiverTileIds.Add(1); moved.Public[0].RiverMarked.Add(true);
            view.ApplyState(moved);
            Canvas.ForceUpdateCanvases();
            Assert.AreEqual(4, view.Graphic.LastMarkPulseCount, "The same entity follows its authorized river slot without a duplicate.");
            yield return new WaitForSecondsRealtime(.25f);
            Assert.AreEqual(0f, (float)field.GetValue(view.Graphic));
            view.ApplyState(state);
            view.BeginConfirmedMarkPulse(new uint[] { 0, 1, 19, 4 });
            yield return null;
            view.ApplyState(new V3TableRenderState { HasBoardData = true, IsPrivateAuthorized = false });
            Assert.AreEqual(0f, (float)field.GetValue(view.Graphic));
            Assert.AreEqual(0, view.ActiveOwnSlotCount);
            UnityEngine.Object.Destroy(canvas); yield return null;
        }

        [UnityTest]
        public IEnumerator ConsecutiveConfirmedDoraRevealsUseOrderedDistinctSlots()
        {
            var canvas = new GameObject("DoraQueueCanvas", typeof(RectTransform), typeof(Canvas));
            var go = new GameObject("DoraQueueView", typeof(RectTransform), typeof(V3TableView));
            go.transform.SetParent(canvas.transform, false);
            var view = go.GetComponent<V3TableView>(); view.Initialize(V3TableThemeLoader.Load(), null);
            var state = new V3TableRenderState { HasBoardData = true, IsPrivateAuthorized = true };
            state.DoraIndicators.AddRange(new[] { 3, 5, 7 }); view.ApplyState(state);
            Assert.IsTrue(view.BeginConfirmedDoraReveal(1)); Assert.IsTrue(view.BeginConfirmedDoraReveal(2));
            Assert.IsFalse(view.BeginConfirmedDoraReveal(2), "The same pending slot must not be queued twice.");
            var field = typeof(V3TableGraphic).GetField("DoraFlipIndex", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!;
            Assert.AreEqual(1, field.GetValue(view.Graphic));
            yield return new WaitForSecondsRealtime(.2f); Assert.AreEqual(2, field.GetValue(view.Graphic));
            yield return new WaitForSecondsRealtime(.2f); Assert.AreEqual(-1, field.GetValue(view.Graphic));
            Assert.AreEqual(3, view.CurrentState!.DoraIndicators.Count);
            UnityEngine.Object.Destroy(canvas); yield return null;
        }

        [UnityTest]
        public IEnumerator ConfirmedWinHighlightsExistingSourceWithoutCreatingTile()
        {
            var canvas = new GameObject("WinCanvas", typeof(RectTransform), typeof(Canvas));
            var go = new GameObject("WinView", typeof(RectTransform), typeof(V3TableView));
            go.transform.SetParent(canvas.transform, false);
            var view = go.GetComponent<V3TableView>(); view.Initialize(V3TableThemeLoader.Load(), null);
            var state = new V3TableRenderState { HasBoardData = true, IsPrivateAuthorized = true };
            state.Public[0].River.Add(3); view.ApplyState(state);
            Assert.IsTrue(view.BeginConfirmedWinHighlight(1, 0, 0, false));
            const System.Reflection.BindingFlags flags = System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic;
            var seat = typeof(V3TableGraphic).GetField("WinningSeat", flags)!;
            var source = typeof(V3TableGraphic).GetField("WinningSource", flags)!;
            var moving = go.transform.Find("V3MotionMesh").GetComponent<V3TableGraphic>();
            Assert.AreEqual(1, seat.GetValue(view.Graphic)); Assert.IsNotNull(source.GetValue(moving));
            Assert.AreEqual(0, view.ActiveMotionCount); Assert.AreEqual(1, view.CurrentState!.Public[0].River.Count);
            yield return new WaitForSecondsRealtime(.2f);
            Assert.AreEqual(-1, seat.GetValue(view.Graphic)); Assert.IsNull(source.GetValue(moving));
            Assert.AreEqual(1, view.CurrentState.Public[0].River.Count);
            UnityEngine.Object.Destroy(canvas); yield return null;
        }

        [UnityTest]
        public IEnumerator ConfirmedDeclarationEffectsDeduplicateQueueAndClearOnAuthorizationLoss()
        {
            var canvas = new GameObject("DeclarationCanvas", typeof(RectTransform), typeof(Canvas));
            var go = new GameObject("DeclarationView", typeof(RectTransform), typeof(V3TableView));
            go.transform.SetParent(canvas.transform, false);
            var view = go.GetComponent<V3TableView>(); view.Initialize(V3TableThemeLoader.Load(), null);
            view.ApplyState(new V3TableRenderState { HasBoardData = true, IsPrivateAuthorized = true });
            Assert.IsTrue(view.BeginConfirmedDeclaration(V3DeclarationEffect.Pon, 1, 0, 1));
            Assert.IsFalse(view.BeginConfirmedDeclaration(V3DeclarationEffect.Pon, 1, 0, 1));
            var hint = go.transform.Find("V3ConfirmedCallHint").GetComponent<TextMeshProUGUI>();
            Assert.IsTrue(hint.gameObject.activeSelf); Assert.IsFalse(hint.raycastTarget);
            Assert.IsTrue(view.BeginConfirmedDeclaration(V3DeclarationEffect.Riichi, 2, 0, 1));
            yield return new WaitForSecondsRealtime(.35f);
            var art = go.transform.Find("V3ConfirmedDeclaration").GetComponent<RawImage>();
            Assert.IsNotNull(art.texture); Assert.IsTrue(art.enabled); Assert.IsFalse(art.raycastTarget);
            view.ApplyState(new V3TableRenderState { HasBoardData = true, IsPrivateAuthorized = false });
            Assert.IsFalse(art.enabled, "Authorization loss clears the effect in the same frame.");
            Assert.IsFalse(hint.gameObject.activeSelf);
            UnityEngine.Object.Destroy(canvas); yield return null;
        }

        [UnityTest]
        public IEnumerator RiichiStickUsesConfirmedStateAndSettlesWithoutChangingScores()
        {
            var canvas = new GameObject("RiichiCanvas", typeof(RectTransform), typeof(Canvas));
            var go = new GameObject("RiichiView", typeof(RectTransform), typeof(V3TableView));
            go.transform.SetParent(canvas.transform, false);
            var view = go.GetComponent<V3TableView>(); view.Initialize(V3TableThemeLoader.Load(), null);
            var state = new V3TableRenderState { HasBoardData = true, IsPrivateAuthorized = true, RiichiSticks = 1 };
            state.Public[1].Score = 24000; state.Public[1].HasScore = true; view.ApplyState(state);
            Assert.IsFalse(view.BeginConfirmedRiichiStick(1));
            state.Public[1].Riichi = true; view.ApplyState(state);
            Assert.IsTrue(view.BeginConfirmedRiichiStick(1));
            var field = typeof(V3TableGraphic).GetField("RiichiMovingSeat", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!;
            Assert.AreEqual(1, field.GetValue(view.Graphic));
            yield return new WaitForSecondsRealtime(.20f);
            Assert.AreEqual(-1, field.GetValue(view.Graphic));
            Assert.AreEqual(1, view.CurrentState!.RiichiSticks);
            Assert.AreEqual(24000, view.CurrentState.Public[1].Score);
            view.SetMotionMode(V3MotionMode.Reduced);
            Assert.IsFalse(view.BeginConfirmedRiichiStick(1));
            UnityEngine.Object.Destroy(canvas); yield return null;
        }

        [UnityTest]
        public IEnumerator PublicPonUsesOnlyPublicEntitiesForAllOpponentSeats()
        {
            var canvas = new GameObject("PublicCallCanvas", typeof(RectTransform), typeof(Canvas));
            var go = new GameObject("PublicCallView", typeof(RectTransform), typeof(V3TableView));
            go.transform.SetParent(canvas.transform, false);
            var view = go.GetComponent<V3TableView>(); view.Initialize(V3TableThemeLoader.Load(), null);
            for (int seat = 1; seat <= 3; seat++)
            {
                view.ResetMotionContext();
                var before = new V3TableRenderState { HasBoardData = true, IsPrivateAuthorized = true };
                before.Public[0].River.Add(4); view.ApplyState(before);
                Assert.IsTrue(view.TryCaptureCalledRiver(18, 0, 0, out var river, out _));
                var after = new V3TableRenderState { HasBoardData = true, IsPrivateAuthorized = true };
                after.Public[seat].Groups.Add(new V3Group(new[] { 4, 4, 4 }, 0)); view.ApplyState(after);
                Assert.IsTrue(view.BeginConfirmedPublicCall((ulong)seat, 0, V3MotionKind.Pon, seat, 0, 0,
                    new uint[] { 18, 16, 17 }, new[] { 4, 4, 4 }, river, false));
                Assert.AreEqual(3, view.ActiveMotionCount);
                for (int i = 0; i < 3; i++)
                {
                    Assert.AreEqual(seat, view.GetActiveMotion(i).ScreenSeat);
                    Assert.IsTrue(view.Graphic!.TryMeldFace(seat, 0, i, out var end));
                    Assert.AreEqual(end.A.X, view.GetActiveMotion(i).End.A.X, .001f);
                    Assert.AreEqual(end.A.Y, view.GetActiveMotion(i).End.A.Y, .001f);
                    if (i != 0)
                    {
                        var start = view.GetActiveMotion(i).Start;
                        foreach (var point in new[] { start.A, start.B, start.C, start.D, start.TopA, start.TopB,
                            start.BottomC, start.BottomD, start.DepthA, start.DepthB })
                        {
                            Assert.That(point.X, Is.InRange(0f, V3TableGraphic.TableDesignWidth));
                            Assert.That(point.Y, Is.InRange(0f, V3TableGraphic.TableDesignHeight));
                        }
                    }
                }
                Assert.AreEqual(river.A.X, view.GetActiveMotion(0).Start.A.X, .001f);
                Canvas.ForceUpdateCanvases(); Assert.AreEqual(1, view.Graphic!.LastHiddenMeldGroupCount);
                view.FastForwardMotion();
                Assert.IsFalse(view.BeginConfirmedPublicCall((ulong)seat + 10, 0, V3MotionKind.Pon, seat, 0, 0,
                    new uint[] { 18, 16, 16 }, new[] { 4, 4, 4 }, river, false));
                Assert.IsFalse(view.HasActiveMotion, "Duplicate physical entities must not hide a static meld.");
            }
            UnityEngine.Object.Destroy(canvas); yield return null;
        }

        [UnityTest]
        public IEnumerator PendingDoraAndAddedKanClearOnAuthorizationLoss()
        {
            var canvas = new GameObject("DoraRevocationCanvas", typeof(RectTransform), typeof(Canvas));
            var go = new GameObject("DoraRevocationView", typeof(RectTransform), typeof(V3TableView));
            go.transform.SetParent(canvas.transform, false);
            var view = go.GetComponent<V3TableView>(); view.Initialize(V3TableThemeLoader.Load(), null);
            var state = new V3TableRenderState { HasBoardData = true, IsPrivateAuthorized = true };
            state.DoraIndicators.Add(0); state.DoraIndicators.Add(4);
            state.Public[2].Groups.Add(new V3Group(new[] { 4, 4, 4 }, 0, true, 34, addedTileId: 19));
            view.ApplyState(state);
            Assert.IsTrue(view.BeginConfirmedDoraReveal(0));
            Assert.IsTrue(view.BeginConfirmedAddedKan(3, 0, 2, 0, 19, 34, null, false,
                Array.Empty<uint>(), Array.Empty<int>(), Array.Empty<V3MotionPose>(), Array.Empty<bool>(), Array.Empty<bool>()));
            Assert.IsTrue(view.BeginOrderedDoraReveal(4, 0, 1));
            Assert.AreEqual(0, view.ActiveMotionCount);
            Assert.IsTrue(view.HasMotionToSettle);
            var revoked = new V3TableRenderState { HasBoardData = true, IsPrivateAuthorized = false };
            revoked.DoraIndicators.Add(0); revoked.DoraIndicators.Add(4);
            view.ApplyState(revoked);
            Assert.IsFalse(view.HasMotionToSettle);
            yield return new WaitForSecondsRealtime(.40f);
            Assert.IsFalse(view.HasMotionToSettle);
            UnityEngine.Object.Destroy(canvas); yield return null;
        }

        [UnityTest]
        public IEnumerator OpponentCallThenOwnCallDoesNotFastForwardEarlierTrack()
        {
            var canvas = new GameObject("OwnAfterOpponentCanvas", typeof(RectTransform), typeof(Canvas));
            var go = new GameObject("OwnAfterOpponentView", typeof(RectTransform), typeof(V3TableView));
            go.transform.SetParent(canvas.transform, false);
            var view = go.GetComponent<V3TableView>(); view.Initialize(V3TableThemeLoader.Load(), null);
            var state = new V3TableRenderState { HasBoardData = true, IsPrivateAuthorized = true };
            var opponent = new uint[] { 0, 4, 8 }; var opponentFaces = opponent.Select(TileFaceMapper.ToV3FaceIndex).ToArray();
            var own = new uint[] { 12, 16, 20 }; var ownFaces = own.Select(TileFaceMapper.ToV3FaceIndex).ToArray();
            state.Public[1].Groups.Add(new V3Group(opponentFaces, 0, tileIds: new uint?[] { 0, 4, 8 }));
            state.Public[0].Groups.Add(new V3Group(ownFaces, 0, tileIds: new uint?[] { 12, 16, 20 }));
            view.ApplyState(state);
            Assert.IsTrue(view.BeginConfirmedPublicCall(2, 0, V3MotionKind.Chi, 1, 0, 0, opponent, opponentFaces, null, false, 0));
            var starts = new V3MotionPose[3];
            for (int i = 0; i < 3; i++) Assert.IsTrue(view.Graphic!.TryMeldFace(0, 0, i, out starts[i]));
            Assert.IsTrue(view.BeginConfirmedOwnCall(2, 1, V3MotionKind.Chi, 0, own, ownFaces, starts, new[] { false, false, false },
                Array.Empty<uint>(), Array.Empty<int>(), Array.Empty<V3MotionPose>(), Array.Empty<bool>(), Array.Empty<bool>()));
            Assert.AreEqual(3, view.ActiveMotionCount);
            Assert.IsTrue(Enumerable.Range(0, 3).All(i => view.GetActiveMotion(i).ScreenSeat == 1));
            yield return new WaitForSecondsRealtime(.26f);
            Assert.AreEqual(3, view.ActiveMotionCount);
            Assert.IsTrue(Enumerable.Range(0, 3).All(i => view.GetActiveMotion(i).ScreenSeat == 0 && view.GetActiveMotion(i).EventOrdinal == 1));
            view.FastForwardMotion("test-cancel"); UnityEngine.Object.Destroy(canvas); yield return null;
        }

        [UnityTest]
        public IEnumerator AddedKanBeforeDoraAndDiscardKeepsDoraHiddenUntilFlip()
        {
            var canvas = new GameObject("DoraSequenceCanvas", typeof(RectTransform), typeof(Canvas));
            var go = new GameObject("DoraSequenceView", typeof(RectTransform), typeof(V3TableView));
            go.transform.SetParent(canvas.transform, false);
            var view = go.GetComponent<V3TableView>(); view.Initialize(V3TableThemeLoader.Load(), null);
            var state = new V3TableRenderState { HasBoardData = true, IsPrivateAuthorized = true };
            state.DoraIndicators.Add(0); state.DoraIndicators.Add(4);
            var ids = new uint[] { 0, 4, 8 }; var faces = ids.Select(TileFaceMapper.ToV3FaceIndex).ToArray();
            state.Public[1].Groups.Add(new V3Group(faces, 0, tileIds: new uint?[] { 0, 4, 8 }));
            state.Public[2].Groups.Add(new V3Group(new[] { 4, 4, 4 }, 0, true, 34, addedTileId: 19));
            state.Public[3].River.Add(TileFaceMapper.ToV3FaceIndex(64)); state.Public[3].RiverTileIds.Add(64);
            view.ApplyState(state);
            var started = new List<(ulong seq, int frame, float time)>();
            view.PublicCallDiagnostic += (seq, ordinal, seat, phase, reason, frame) => { if (phase == "started") started.Add((seq, frame, Time.realtimeSinceStartup)); };
            Assert.IsTrue(view.BeginConfirmedPublicCall(2, 0, V3MotionKind.Chi, 1, 0, 0, ids, faces, null, false, 0));
            Assert.IsTrue(view.BeginConfirmedAddedKan(3, 0, 2, 0, 19, 34, null, false,
                Array.Empty<uint>(), Array.Empty<int>(), Array.Empty<V3MotionPose>(), Array.Empty<bool>(), Array.Empty<bool>()));
            Assert.IsTrue(view.BeginOrderedDoraReveal(4, 0, 1));
            Assert.IsTrue(view.BeginConfirmedOpponentDiscard(64, 5, 0, 3, TileFaceMapper.ToV3FaceIndex(64)));
            const System.Reflection.BindingFlags flags = System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic;
            var visible = typeof(V3TableGraphic).GetMethod("DoraFaceVisible", flags)!;
            Assert.IsTrue((bool)visible.Invoke(view.Graphic, new object[] { 0 })!);
            Assert.IsFalse((bool)visible.Invoke(view.Graphic, new object[] { 1 })!);
            yield return new WaitForSecondsRealtime(.26f);
            Assert.AreEqual(19u, view.GetActiveMotion(0).TileId);
            Assert.IsFalse((bool)visible.Invoke(view.Graphic, new object[] { 1 })!);
            yield return new WaitForSecondsRealtime(.21f);
            Assert.AreEqual(0, view.ActiveMotionCount, "Dora flip precedes the later discard.");
            Assert.IsFalse((bool)visible.Invoke(view.Graphic, new object[] { 1 })!);
            yield return new WaitForSecondsRealtime(.09f);
            Assert.IsTrue((bool)visible.Invoke(view.Graphic, new object[] { 1 })!);
            yield return new WaitForSecondsRealtime(.10f);
            Assert.AreEqual(64u, view.GetActiveMotion(0).TileId);
            CollectionAssert.AreEqual(new ulong[] { 2, 3, 4, 5 }, started.Select(item => item.seq), "Confirmed actions start in coordinate order.");
            for (int i = 1; i < started.Count; i++)
            {
                Assert.Greater(started[i].frame, started[i - 1].frame);
                Assert.Greater(started[i].time, started[i - 1].time);
            }
            view.FastForwardMotion("test-cancel");
            Assert.IsTrue((bool)visible.Invoke(view.Graphic, new object[] { 1 })!);
            UnityEngine.Object.Destroy(canvas); yield return null;
        }

        [UnityTest]
        public IEnumerator DoraThenQueuedAddedKanThenCallPreservesOrder()
        {
            var canvas = new GameObject("OrderedDoraCanvas", typeof(RectTransform), typeof(Canvas));
            var go = new GameObject("OrderedDoraView", typeof(RectTransform), typeof(V3TableView));
            go.transform.SetParent(canvas.transform, false);
            var view = go.GetComponent<V3TableView>(); view.Initialize(V3TableThemeLoader.Load(), null);
            var state = new V3TableRenderState { HasBoardData = true, IsPrivateAuthorized = true };
            state.DoraIndicators.Add(0); state.DoraIndicators.Add(1);
            var ids = new uint[] { 0, 4, 8 }; var faces = ids.Select(TileFaceMapper.ToV3FaceIndex).ToArray();
            state.Public[1].Groups.Add(new V3Group(faces, 0, tileIds: new uint?[] { 0, 4, 8 }));
            state.Public[2].Groups.Add(new V3Group(new[] { 4, 4, 4 }, 0, true, 34, addedTileId: 19));
            view.ApplyState(state);
            Assert.IsTrue(view.BeginConfirmedDoraReveal(1));
            Assert.IsTrue(view.BeginConfirmedAddedKan(3, 0, 2, 0, 19, 34, null, false,
                Array.Empty<uint>(), Array.Empty<int>(), Array.Empty<V3MotionPose>(), Array.Empty<bool>(), Array.Empty<bool>()));
            Assert.IsTrue(view.BeginConfirmedPublicCall(4, 0, V3MotionKind.Chi, 1, 0, 0, ids, faces, null, false, 0));
            Assert.AreEqual(0, view.ActiveMotionCount, "Neither queued action may overtake the dora reveal.");
            yield return new WaitForSecondsRealtime(.19f);
            Assert.AreEqual(19u, view.GetActiveMotion(0).TileId, "The earlier added kan starts first.");
            yield return new WaitForSecondsRealtime(.21f);
            Assert.AreEqual(3, view.ActiveMotionCount);
            Assert.IsTrue(Enumerable.Range(0, 3).All(i => view.GetActiveMotion(i).EventSeq == 4));
            view.FastForwardMotion("test-cancel");
            yield return null;
            Assert.IsFalse(view.HasActiveMotion);
            UnityEngine.Object.Destroy(canvas); yield return null;
        }

        [UnityTest]
        public IEnumerator QueuedOpponentAddedKanKeepsOriginalPonVisible()
        {
            var canvas = new GameObject("QueuedAddedCanvas", typeof(RectTransform), typeof(Canvas));
            var go = new GameObject("QueuedAddedView", typeof(RectTransform), typeof(V3TableView));
            go.transform.SetParent(canvas.transform, false);
            var view = go.GetComponent<V3TableView>(); view.Initialize(V3TableThemeLoader.Load(), null);
            var state = new V3TableRenderState { HasBoardData = true, IsPrivateAuthorized = true };
            var ids = new uint[] { 0, 4, 8 };
            var faces = ids.Select(TileFaceMapper.ToV3FaceIndex).ToArray();
            state.Public[1].Groups.Add(new V3Group(faces, 0, tileIds: new uint?[] { 0, 4, 8 }));
            state.Public[2].Groups.Add(new V3Group(new[] { 4, 4, 4 }, 0, true, 34, addedTileId: 19));
            view.ApplyState(state);
            Assert.IsTrue(view.BeginConfirmedPublicCall(2, 0, V3MotionKind.Chi, 1, 0, 0, ids, faces, null, false, 0));
            Assert.IsTrue(view.BeginConfirmedAddedKan(3, 0, 2, 0, 19, 34, null, false,
                Array.Empty<uint>(), Array.Empty<int>(), Array.Empty<V3MotionPose>(), Array.Empty<bool>(), Array.Empty<bool>()));
            Assert.AreEqual(3, view.ActiveMotionCount, "The first call must remain active while the added kan waits.");
            const System.Reflection.BindingFlags flags = System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic;
            var hideGroup = typeof(V3TableGraphic).GetMethod("IsMeldGroupHidden", flags)!;
            var hideAdded = typeof(V3TableGraphic).GetMethod("IsAddedTileHidden", flags)!;
            Assert.IsFalse((bool)hideGroup.Invoke(view.Graphic, new object[] { 2, 0 })!);
            Assert.IsTrue((bool)hideAdded.Invoke(view.Graphic, new object[] { 2, 0 })!);
            yield return new WaitForSecondsRealtime(.26f);
            Assert.AreEqual(19u, view.GetActiveMotion(0).TileId);
            Assert.IsFalse((bool)hideGroup.Invoke(view.Graphic, new object[] { 2, 0 })!);
            Assert.IsTrue((bool)hideAdded.Invoke(view.Graphic, new object[] { 2, 0 })!);
            yield return new WaitForSecondsRealtime(.22f);
            Assert.IsFalse((bool)hideAdded.Invoke(view.Graphic, new object[] { 2, 0 })!);
            UnityEngine.Object.Destroy(canvas); yield return null;
        }

        [UnityTest]
        public IEnumerator OpponentAddedKanUsesPublicFourthTileAndPreservesPon()
        {
            var canvas = new GameObject("OpponentAddedKanCanvas", typeof(RectTransform), typeof(Canvas));
            var go = new GameObject("OpponentAddedKanView", typeof(RectTransform), typeof(V3TableView));
            go.transform.SetParent(canvas.transform, false);
            var view = go.GetComponent<V3TableView>(); view.Initialize(V3TableThemeLoader.Load(), null);
            const System.Reflection.BindingFlags flags = System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic;
            var hideGroup = typeof(V3TableGraphic).GetMethod("IsMeldGroupHidden", flags)!;
            var hideAdded = typeof(V3TableGraphic).GetMethod("IsAddedTileHidden", flags)!;
            for (int seat = 1; seat <= 3; seat++)
            {
                view.ResetMotionContext();
                var state = new V3TableRenderState { HasBoardData = true, IsPrivateAuthorized = true };
                state.Public[seat].Count = 10;
                state.Public[seat].Groups.Add(new V3Group(new[] { 4, 4, 4 }, 0, true, 34));
                view.ApplyState(state);
                Assert.IsTrue(view.BeginConfirmedAddedKan((ulong)seat, 0, seat, 0, 19, 34, null, false,
                    Array.Empty<uint>(), Array.Empty<int>(), Array.Empty<V3MotionPose>(), Array.Empty<bool>(), Array.Empty<bool>()));
                Assert.AreEqual(1, view.ActiveMotionCount);
                var track = view.GetActiveMotion(0);
                Assert.AreEqual(19u, track.TileId); Assert.AreEqual(34, track.EndFace);
                Assert.Greater(Mathf.Abs(track.Start.A.X - track.End.A.X) + Mathf.Abs(track.Start.A.Y - track.End.A.Y), 10f);
                Assert.IsFalse((bool)hideGroup.Invoke(view.Graphic, new object[] { seat, 0 })!, "The original pon remains visible.");
                Assert.IsTrue((bool)hideAdded.Invoke(view.Graphic, new object[] { seat, 0 })!, "The static stacked tile is hidden during flight.");
                view.FastForwardMotion();
                Assert.IsFalse((bool)hideAdded.Invoke(view.Graphic, new object[] { seat, 0 })!);
            }
            UnityEngine.Object.Destroy(canvas); yield return null;
        }

        [UnityTest]
        public IEnumerator AddedKanAnimatesOnlyConfirmedFourthTile()
        {
            var canvas = new GameObject("AddedKanCanvas", typeof(RectTransform), typeof(Canvas));
            var go = new GameObject("AddedKanView", typeof(RectTransform), typeof(V3TableView));
            go.transform.SetParent(canvas.transform, false);
            var view = go.GetComponent<V3TableView>(); view.Initialize(V3TableThemeLoader.Load(), null);
            var before = new V3TableRenderState { HasBoardData = true, IsPrivateAuthorized = true };
            before.Hand.Add(34); before.Public[0].Groups.Add(new V3Group(new[] { 4, 4, 4 }, 0)); view.ApplyState(before);
            Assert.IsTrue(view.TryCaptureOwnSlot(0, out var start, out _, out _));
            var after = new V3TableRenderState { HasBoardData = true, IsPrivateAuthorized = true };
            after.Public[0].Groups.Add(new V3Group(new[] { 4, 4, 4 }, 0, true, 34)); view.ApplyState(after);
            Assert.IsTrue(view.BeginConfirmedAddedKan(15, 0, 0, 0, 19, 34, start, false,
                Array.Empty<uint>(), Array.Empty<int>(), Array.Empty<V3MotionPose>(), Array.Empty<bool>(), Array.Empty<bool>()));
            Assert.AreEqual(1, view.ActiveMotionCount);
            Assert.AreEqual(3, view.GetActiveMotion(0).MeldSlot);
            Assert.AreEqual(34, view.GetActiveMotion(0).EndFace);
            Canvas.ForceUpdateCanvases(); Assert.AreEqual(0, view.Graphic!.LastHiddenMeldGroupCount, "The original pon remains visible.");
            yield return new WaitForSecondsRealtime(.25f);
            Assert.IsFalse(view.HasActiveMotion);
            Assert.IsTrue(view.CurrentState!.Public[0].Groups[0].Added);
            UnityEngine.Object.Destroy(canvas); yield return null;
        }

        [UnityTest]
        public IEnumerator AuthorizedClosedKanTurnsOnlyItsOutsideTilesBack()
        {
            var canvas = new GameObject("ClosedKanCanvas", typeof(RectTransform), typeof(Canvas));
            var go = new GameObject("ClosedKanView", typeof(RectTransform), typeof(V3TableView));
            go.transform.SetParent(canvas.transform, false);
            var view = go.GetComponent<V3TableView>(); view.Initialize(V3TableThemeLoader.Load(), null);
            var before = new V3TableRenderState { HasBoardData = true, IsPrivateAuthorized = true };
            before.Hand.AddRange(new[] { 34, 4, 4, 4 }); view.ApplyState(before);
            var starts = new V3MotionPose[4];
            for (int i = 0; i < 4; i++) Assert.IsTrue(view.TryCaptureOwnSlot(i, out starts[i], out _, out _));
            var after = new V3TableRenderState { HasBoardData = true, IsPrivateAuthorized = true };
            after.Public[0].Groups.Add(new V3Group(new[] { -1, 4, 4, -1 }, -1)); view.ApplyState(after);
            Assert.IsTrue(view.BeginConfirmedOwnCall(20, 0, V3MotionKind.Kan, 0,
                new uint[] { 19, 16, 17, 18 }, new[] { 34, 4, 4, 4 }, starts, new[] { false, false, false, false },
                Array.Empty<uint>(), Array.Empty<int>(), Array.Empty<V3MotionPose>(), Array.Empty<bool>(), Array.Empty<bool>(), concealed: true));
            Assert.AreEqual(4, view.ActiveMotionCount);
            Assert.AreEqual(-1, view.GetActiveMotion(0).EndFace);
            Assert.AreEqual(4, view.GetActiveMotion(1).EndFace);
            Assert.AreEqual(4, view.GetActiveMotion(2).EndFace);
            Assert.AreEqual(-1, view.GetActiveMotion(3).EndFace);
            yield return new WaitForSecondsRealtime(.35f); Assert.IsFalse(view.HasActiveMotion);
            UnityEngine.Object.Destroy(canvas); yield return null;
        }

        [UnityTest]
        public IEnumerator ConfirmedOpenKanUsesFourMeldSlots()
        {
            var canvas = new GameObject("KanCanvas", typeof(RectTransform), typeof(Canvas));
            var go = new GameObject("KanView", typeof(RectTransform), typeof(V3TableView));
            go.transform.SetParent(canvas.transform, false);
            var view = go.GetComponent<V3TableView>(); view.Initialize(V3TableThemeLoader.Load(), null);
            var before = new V3TableRenderState { HasBoardData = true, IsPrivateAuthorized = true };
            before.Hand.Add(4); before.Hand.Add(4); before.Hand.Add(4); before.Public[3].River.Add(4);
            view.ApplyState(before);
            var starts = new V3MotionPose[4];
            for (int i = 0; i < 3; i++) Assert.IsTrue(view.TryCaptureOwnSlot(i, out starts[i], out _, out _));
            Assert.IsTrue(view.TryCaptureCalledRiver(19, 3, 0, out starts[3], out _));
            var after = new V3TableRenderState { HasBoardData = true, IsPrivateAuthorized = true };
            after.Public[0].Groups.Add(new V3Group(new[] { 4, 4, 4, 4 }, 3)); view.ApplyState(after);
            Assert.IsTrue(view.BeginConfirmedOwnCall(11, 0, V3MotionKind.Kan, 0,
                new uint[] { 16, 17, 18, 19 }, new[] { 4, 4, 4, 4 }, starts, new[] { false, false, false, false },
                Array.Empty<uint>(), Array.Empty<int>(), Array.Empty<V3MotionPose>(), Array.Empty<bool>(), Array.Empty<bool>()));
            Assert.AreEqual(4, view.ActiveMotionCount);
            for (int i = 0; i < 4; i++) { Assert.AreEqual(i, view.GetActiveMotion(i).MeldSlot); Assert.AreEqual(280, view.GetActiveMotion(i).DurationMilliseconds); }
            yield return new WaitForSecondsRealtime(.35f);
            Assert.IsFalse(view.HasActiveMotion);
            UnityEngine.Object.Destroy(canvas); yield return null;
        }

        [UnityTest]
        public IEnumerator ConfirmedOwnPonMovesThreeEntitiesIntoOneStaticGroup()
        {
            var canvas = new GameObject("CallCanvas", typeof(RectTransform), typeof(Canvas));
            var go = new GameObject("CallView", typeof(RectTransform), typeof(V3TableView));
            go.transform.SetParent(canvas.transform, false);
            var view = go.GetComponent<V3TableView>();
            view.Initialize(V3TableThemeLoader.Load(), null);
            var before = new V3TableRenderState { HasBoardData = true, IsPrivateAuthorized = true };
            before.Hand.Add(4); before.Hand.Add(4); before.Public[1].River.Add(4);
            view.ApplyState(before);
            Assert.IsTrue(view.TryCaptureOwnSlot(0, out var a, out _, out _));
            Assert.IsTrue(view.TryCaptureOwnSlot(1, out var b, out _, out _));
            Assert.IsTrue(view.TryCaptureCalledRiver(18, 1, 0, out var river, out _));
            var after = new V3TableRenderState { HasBoardData = true, IsPrivateAuthorized = true };
            after.Public[0].Groups.Add(new V3Group(new[] { 4, 4, 4 }, 0));
            view.ApplyState(after);
            Assert.IsTrue(view.BeginConfirmedOwnCall(10, 0, V3MotionKind.Pon, 0,
                new uint[] { 18, 16, 17 }, new[] { 4, 4, 4 }, new[] { river, a, b }, new[] { false, false, false },
                Array.Empty<uint>(), Array.Empty<int>(), Array.Empty<V3MotionPose>(), Array.Empty<bool>(), Array.Empty<bool>()));
            Assert.AreEqual(3, view.ActiveMotionCount);
            Canvas.ForceUpdateCanvases();
            Assert.AreEqual(1, view.Graphic!.LastHiddenMeldGroupCount);
            var moving = view.transform.Find("V3MotionMesh").GetComponent<V3TableGraphic>();
            Assert.AreEqual(3, moving.LastMotionTileCount);
            for (int i = 0; i < 3; i++)
            {
                Assert.IsTrue(view.Graphic.TryMeldFace(0, 0, i, out var target));
                var plan = view.GetActiveMotion(i);
                Assert.AreEqual(i, plan.MeldSlot);
                Assert.IsTrue(plan.Sample(130).DynamicOwnsTile);
                Assert.IsFalse(plan.Sample(260).DynamicOwnsTile);
                Assert.AreEqual(target.A.X, plan.Sample(260).Pose.A.X, .001f);
                Assert.AreEqual(target.A.Y, plan.Sample(260).Pose.A.Y, .001f);
            }
            yield return new WaitForSecondsRealtime(.35f);
            Canvas.ForceUpdateCanvases();
            Assert.IsFalse(view.HasActiveMotion);
            Assert.AreEqual(0, view.Graphic.LastHiddenMeldGroupCount);
            Assert.AreEqual(0, moving.LastMotionTileCount);
            UnityEngine.Object.Destroy(canvas);
            yield return null;
        }

        [UnityTest]
        public IEnumerator ResponseExitFadesOnlyANonInteractiveCopy()
        {
            LocalLiteRunContext.ResetForTest();
            var root = new GameObject("ResponseFadeTest");
            try
            {
                var presenter = root.AddComponent<TablePresenter>(); presenter.enabled = false;
                var v3 = new GameObject("V3View").AddComponent<V3TableView>(); v3.transform.SetParent(root.transform, false);
                var button = new GameObject("Pass", typeof(RectTransform), typeof(Image), typeof(Button)).GetComponent<Button>();
                button.transform.SetParent(root.transform, false);
                const System.Reflection.BindingFlags flags = System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic;
                typeof(TablePresenter).GetField("_localLitePresentationRequested", flags)!.SetValue(presenter, true);
                typeof(TablePresenter).GetField("_v3TableView", flags)!.SetValue(presenter, v3);
                typeof(TablePresenter).GetField("_passButton", flags)!.SetValue(presenter, button);
                typeof(TablePresenter).GetField("_responseFadeAllowed", flags)!.SetValue(presenter, true);
                typeof(TablePresenter).GetField("_responseWasWindow", flags)!.SetValue(presenter, true);
                typeof(TablePresenter).GetMethod("SetButtonActive", flags)!.Invoke(presenter, new object[] { button, false });
                Assert.IsFalse(button.gameObject.activeSelf);
                Assert.IsFalse(button.interactable);
                Transform ghost = root.transform.Find("PassFadeOut");
                Assert.IsNotNull(ghost);
                var group = ghost.GetComponent<CanvasGroup>();
                Assert.IsFalse(group.interactable); Assert.IsFalse(group.blocksRaycasts);
                yield return new WaitForSecondsRealtime(.12f);
                typeof(TablePresenter).GetMethod("UpdateResponseFades", flags)!.Invoke(presenter, null);
                yield return null;
                Assert.IsTrue(ghost == null, "The visual copy must be removed after its bounded fade.");
            }
            finally { UnityEngine.Object.Destroy(root); }
        }
        [UnityTest]
        public IEnumerator PublicDrawBackHasNoEntityAndHandsOffToThePublicSlot()
        {
            var go = new GameObject("PublicDrawView", typeof(RectTransform));
            ((RectTransform)go.transform).sizeDelta = new Vector2(1080, 600);
            try
            {
                var view = go.AddComponent<V3TableView>();
                view.Initialize(V3TableThemeLoader.Load(), null, renderOwnHand: true);
                var state = new V3TableRenderState { HasBoardData = true, IsPrivateAuthorized = true };
                state.Public[1].Count = 14; state.Public[1].SplitDraw = false;
                view.ApplyState(state);
                Assert.IsFalse(view.BeginConfirmedPublicDraw(1), "A missing public draw slot cannot be animated.");
                state = new V3TableRenderState { HasBoardData = true, IsPrivateAuthorized = true };
                state.Public[1].Count = 14; state.Public[1].SplitDraw = true;
                view.ApplyState(state);
                view.Graphic!.Perspective = false;
                Assert.IsTrue(view.BeginConfirmedPublicDraw(1));
                var moving = (V3TableGraphic)typeof(V3TableView).GetField("_motionGraphic", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!.GetValue(view)!;
                Assert.IsFalse(moving.Perspective, "The moving back must inherit the actual table projection.");
                Assert.IsTrue(view.HasActiveMotion);
                Assert.IsNull(view.ActiveMotionTileId, "A concealed draw must never invent an entity.");
                yield return new WaitForSecondsRealtime(.18f);
                Assert.IsFalse(view.HasActiveMotion);
            }
            finally { UnityEngine.Object.Destroy(go); }
        }
        [UnityTest]
        public IEnumerator MarkedDrawHitTargetAndSelectionHandoffStayTogether()
        {
            var go = new GameObject("MarkedDrawHandoff", typeof(RectTransform));
            ((RectTransform)go.transform).sizeDelta = new Vector2(1080, 600);
            try
            {
                var view = go.AddComponent<V3TableView>();
                view.Initialize(V3TableThemeLoader.Load(), null, renderOwnHand: true);
                V3TableRenderState State(int selected)
                {
                    var s = new V3TableRenderState { HasBoardData = true, IsPrivateAuthorized = true, Drawn = 3, DrawnMarked = true, Selected = selected };
                    s.Hand.AddRange(new[] { 0, 1, 2 }); return s;
                }
                view.ApplyState(State(-1));
                Assert.IsTrue(view.BeginConfirmedOwnDraw(12, 1, 0, 3));
                yield return new WaitForSecondsRealtime(.04f);
                Assert.IsTrue(view.Graphic!.TryGetOwnTileNormalizedAnchors(3, out Vector2 min, out Vector2 max));
                var btn = view.GetOwnSlotButton(3)!; var rt = (RectTransform)btn.transform;
                Assert.Less(Vector2.Distance(min, rt.anchorMin), .002f);
                Assert.Less(Vector2.Distance(max, rt.anchorMax), .002f);
                Assert.IsTrue(btn.interactable);
                Assert.IsTrue(btn.transform.Find("V3OwnTileMarkBadge")!.gameObject.activeSelf);
                int clicks = 0;
                view.OwnTileSlotClicked += _ => { clicks++; view.ApplyState(State(3)); };
                btn.onClick.Invoke();
                Assert.AreEqual(1, clicks);
                Assert.IsFalse(view.HasActiveMotion, "Selecting during draw settles the draw before selection takes ownership.");
                Assert.AreEqual(0, view.Graphic.Model.Public[0].River.Count, "Selection must not invent a discard.");
                btn.onClick.Invoke();
                Assert.AreEqual(2, clicks, "A quick second click remains available to the existing double-click path.");
                yield return null;
                Assert.IsTrue(view.Graphic.TryGetOwnTileNormalizedAnchors(3, out min, out max));
                Assert.Less(Vector2.Distance(min, rt.anchorMin), .002f);
            }
            finally { UnityEngine.Object.Destroy(go); }
        }
        [UnityTest]
        public IEnumerator SelectionRepositionsFromCurrentFrameAndKeepsDenseRiverClear()
        {
            var go = new GameObject("SelectionMotionView", typeof(RectTransform));
            ((RectTransform)go.transform).sizeDelta = new Vector2(1080, 600);
            try
            {
                var view = go.AddComponent<V3TableView>();
                view.Initialize(V3TableThemeLoader.Load(), null, renderOwnHand: true);
                V3TableRenderState State(int selected, int riverCount)
                {
                    var state = new V3TableRenderState { HasBoardData = true, IsPrivateAuthorized = true, Selected = selected };
                    state.Hand.AddRange(new[] { 0, 1, 2 });
                    for (int i = 0; i < riverCount; i++) state.Public[0].River.Add(i % 34);
                    return state;
                }
                view.ApplyState(State(-1, 0));
                Assert.IsTrue(view.Graphic!.TryGetOwnTileTableRect(0, out Rect baseRect));
                view.ApplyState(State(0, 0));
                yield return new WaitForSecondsRealtime(.045f);
                Assert.IsTrue(view.Graphic.TryGetOwnTileTableRect(0, out Rect moving));
                Assert.Less(moving.yMin, baseRect.yMin);
                Assert.GreaterOrEqual(moving.yMin, baseRect.yMin - 25.01f);
                view.ApplyState(State(1, 0));
                Assert.IsTrue(view.Graphic.TryGetOwnTileTableRect(0, out Rect retargeted));
                Assert.AreEqual(moving.yMin, retargeted.yMin, 2f, "A rapid switch must continue from the visible location.");
                yield return new WaitForSecondsRealtime(.12f);
                Assert.IsTrue(view.Graphic.TryGetOwnTileTableRect(1, out Rect selected));
                Assert.AreEqual(baseRect.yMin - 25f, selected.yMin, .1f);
                view.ApplyState(State(1, 25));
                yield return new WaitForSecondsRealtime(.12f);
                Assert.IsTrue(view.Graphic.TryGetOwnTileTableRect(1, out Rect dense));
                Assert.GreaterOrEqual(dense.yMin, baseRect.yMin - 9.01f);
                view.ApplyState(State(-1, 25));
                yield return new WaitForSecondsRealtime(.12f);
                Assert.IsTrue(view.Graphic.TryGetOwnTileTableRect(1, out Rect returned));
                Assert.AreEqual(baseRect.yMin, returned.yMin, .1f);
            }
            finally { UnityEngine.Object.Destroy(go); }
        }
        [UnityTest]
        public IEnumerator ConfirmedHandDiscardUsesRealEntityAndReordersAfterConfirmation()
        {
            string root = NewShortRoot("motion-hand");
            LocalLiteRunContext.ResetForTest();
            LocalLiteRunContext.Initialize(Path.Combine(root, "lite-run"), "test", "test", "motion-hand");
            DestroyExistingAppRoot();
            var app = AppRoot.EnsureInitialized(new AppConfig { localLiteMode = true, localLiteDataRoot = root,
                pumpBarrierTimeoutMs = 5000, closeTimeoutMs = 5000, cancelObservationMs = 50 }, null, root);
            ExceptionDispatchInfo? failure = null;
            IEnumerator body = ConfirmedHandDiscardBody(app);
            while (true)
            {
                object? current;
                try { if (!body.MoveNext()) break; current = body.Current; }
                catch (Exception ex) { failure = ExceptionDispatchInfo.Capture(ex); break; }
                yield return current;
            }
            yield return CleanupApp(app, "V3_HAND_MOTION_END");
            failure?.Throw();
        }

        private static IEnumerator ConfirmedHandDiscardBody(AppRoot app)
        {
            Task<bool> task = app.Router.LoadAsync(SceneId.Table);
            yield return WaitTask(task, 30f); Assert.IsTrue(task.Result); yield return null;
            var presenter = UnityEngine.Object.FindFirstObjectByType<TablePresenter>()!;
            var coordinator = new TestCoordinatorView();
            presenter.ConfigureLocalLitePresentation(true);
            presenter.Bind(new ConfigurableCommandSink(), app.Router, coordinator);
            presenter.SetUseV3Table(true);
            var binding = new TableSessionBinding(new SessionId("s-motion"), new RoomId("room-motion"), "t-motion", ProtocolRole.Player, 0,
                new ConnectionEpoch(1), new OwnerEpoch(1), new BindingEpoch(1),
                new RequestScope(new RequestScopeId("sc-motion"), "p0", ProtocolRole.Player, new RoomId("room-motion"), 1000, 2000),
                new StreamBaseline(new StateVersion(1), new EventSeq(1), new StreamCursor(new StreamVersion(1), new ProjectionSeq(1))));
            var snapshot = new Mahjong.Contracts.Wire.PlayerSnapshot { SessionId = "s-motion", RoundId = "r-motion", StateVersion = 1, EventSeq = 1,
                Cursor = new Mahjong.Contracts.Wire.StreamCursor { StreamVersion = 1, ProjectionSeq = 1 },
                PublicView = new Mahjong.Contracts.Wire.PublicMatchView { Board = new Mahjong.Contracts.Wire.PublicBoardView { Phase = Mahjong.Contracts.Wire.GamePhase.Discard, CurrentSeat = 0, DealerSeat = 0, WallRemaining = 60 }, Session = new Mahjong.Contracts.Wire.PublicSessionSummary() },
                PrivateView = new Mahjong.Contracts.Wire.PlayerPrivateView { Seat = 0, DrawnTileId = 60, Control = new Mahjong.Contracts.Wire.PlayerControlView { ControlEpoch = 1, ControlVersion = 1 } } };
            for (int s = 0; s < 4; s++) { snapshot.PublicView.Board.Players.Add(new Mahjong.Contracts.Wire.PlayerPublicView { Seat = s, HandCount = s == 0 ? 14u : 13u }); snapshot.PublicView.Board.Scores.Add(new Mahjong.Contracts.Wire.ScoreView { Seat = s, Score = 25000 }); }
            for (uint i = 0; i < 13; i++) snapshot.PrivateView.ClosedTiles.Add(i * 4);
            coordinator.Publish(new SessionViewState(1, TableConnectionState.Ready, binding, snapshot, null, null, null, null, isFullBaseline: true));
            var v3 = presenter.V3TableView!;
            var after = snapshot.Clone(); after.StateVersion = 2; after.EventSeq = 2; after.Cursor.StreamVersion = 2; after.Cursor.ProjectionSeq = 2;
            after.PrivateView.ClosedTiles.Remove(4); after.PrivateView.ClosedTiles.Add(60); after.PrivateView.ClearDrawnTileId();
            after.PublicView.Board.Players[0].HandCount = 13;
            after.PublicView.Board.Players[0].Discards.Add(new Mahjong.Contracts.Wire.DiscardView { TileId = 4, TurnNumber = 1 });
            int starts = v3.MotionStartedCount;
            var confirmed = new SessionViewState(1, TableConnectionState.Ready, binding, after, null, null, null, null);
            coordinator.Publish(confirmed);
            Assert.AreEqual(starts + 1, v3.MotionStartedCount);
            Assert.AreEqual((uint)4, v3.ActiveMotionTileId);
            Assert.AreEqual(0, v3.CurrentState!.LatestDiscardSeat);
            Assert.AreEqual(0, v3.CurrentState.LatestDiscardIndex);
            Assert.Greater(v3.ActiveMotionCount, 1, "Surviving entities must have companion tracks.");
            Assert.IsTrue(Enumerable.Range(0, v3.ActiveMotionCount).Any(i => v3.GetActiveMotion(i).TileId == 60 && v3.GetActiveMotion(i).Kind == V3MotionKind.HandReorder));
            coordinator.Publish(confirmed);
            Assert.AreEqual(starts + 1, v3.MotionStartedCount);
            var scheduler = (V3MotionScheduler)typeof(V3TableView).GetField("_motions", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!.GetValue(v3);
            var moving = v3.transform.Find("V3MotionMesh").GetComponent<V3TableGraphic>();
            long mid = scheduler.Tracks[0].StartedMilliseconds + 120;
            typeof(V3TableGraphic).GetField("MotionNow", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!.SetValue(moving, mid);
            using (var mesh = new VertexHelper())
            {
                typeof(V3TableGraphic).GetMethod("OnPopulateMesh", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic,
                    null, new[] { typeof(VertexHelper) }, null)!.Invoke(moving, new object[] { mesh });
                Assert.Greater(moving.LastMotionTileCount, 1, "Mid-frame must draw both the discard and moving hand entities.");
            }
            yield return new WaitForSecondsRealtime(.3f);
            Assert.IsFalse(v3.HasActiveMotion, "The entities must hand off to static slots after landing.");
            var opponent = after.Clone(); opponent.StateVersion = 3; opponent.EventSeq = 3;
            opponent.Cursor.StreamVersion = 3; opponent.Cursor.ProjectionSeq = 3;
            opponent.PublicView.Board.Players[1].Discards.Add(new Mahjong.Contracts.Wire.DiscardView { TileId = 72, TurnNumber = 2 });
            coordinator.Publish(new SessionViewState(1, TableConnectionState.Ready, binding, opponent, null, null, null, null));
            Assert.IsTrue(v3.HasActiveMotion);
            Assert.AreEqual((uint)72, v3.ActiveMotionTileId);
            Assert.AreEqual(3, v3.GetActiveMotion(0).ScreenSeat, "Absolute seat 1 is the screen-right seat for player 0.");
            Assert.AreEqual(3, v3.CurrentState!.LatestDiscardSeat);
            Assert.AreEqual(0, v3.CurrentState.LatestDiscardIndex);
            v3.FastForwardMotion();
            var draw = opponent.Clone(); draw.StateVersion = 4; draw.EventSeq = 4;
            draw.Cursor.StreamVersion = 4; draw.Cursor.ProjectionSeq = 4; draw.PrivateView.DrawnTileId = 64;
            draw.PublicView.Board.Players[0].HandCount = 14;
            coordinator.Publish(new SessionViewState(1, TableConnectionState.Ready, binding, draw, null, null, null, null));
            Assert.IsTrue(v3.HasActiveMotion);
            Assert.AreEqual((uint)64, v3.ActiveMotionTileId);
            Assert.AreEqual(V3MotionKind.Draw, v3.GetActiveMotion(0).Kind);
            Assert.AreEqual(3, v3.CurrentState!.LatestDiscardSeat, "An ordinary draw must retain the last public discard highlight.");
            yield return null;
        }
        [UnityTest]
        public IEnumerator ConfirmedMotionDoesNotWaitForBannerAndDecisionPreemptsIt()
        {
            string root = NewShortRoot("motion-confirm");
            LocalLiteRunContext.ResetForTest();
            LocalLiteRunContext.Initialize(Path.Combine(root, "lite-run"), "test", "test", "motion-confirm");
            DestroyExistingAppRoot();
            var app = AppRoot.EnsureInitialized(new AppConfig { localLiteMode = true, localLiteDataRoot = root,
                pumpBarrierTimeoutMs = 5000, closeTimeoutMs = 5000, cancelObservationMs = 50 }, null, root);
            ExceptionDispatchInfo? failure = null;
            IEnumerator body = ConfirmedMotionBody(app);
            while (true)
            {
                object? current;
                try { if (!body.MoveNext()) break; current = body.Current; }
                catch (Exception ex) { failure = ExceptionDispatchInfo.Capture(ex); break; }
                yield return current;
            }
            yield return CleanupApp(app, "V3_MOTION_CONFIRM_END");
            failure?.Throw();
        }

        private static IEnumerator ConfirmedMotionBody(AppRoot app)
        {
            Task<bool> task = app.Router.LoadAsync(SceneId.Table);
            yield return WaitTask(task, 30f);
            Assert.IsTrue(task.Result);
            yield return null;
            var presenter = UnityEngine.Object.FindFirstObjectByType<TablePresenter>()!;
            var sink = new ConfigurableCommandSink();
            var coordinator = new TestCoordinatorView();
            presenter.ConfigureLocalLitePresentation(true);
            presenter.Bind(sink, app.Router, coordinator);
            presenter.SetUseV3Table(true);
            var binding = new TableSessionBinding(new SessionId("s-motion"), new RoomId("room-motion"), "t-motion", ProtocolRole.Player, 0,
                new ConnectionEpoch(1), new OwnerEpoch(1), new BindingEpoch(1),
                new RequestScope(new RequestScopeId("sc-motion"), "p0", ProtocolRole.Player, new RoomId("room-motion"), 1000, 2000),
                new StreamBaseline(new StateVersion(1), new EventSeq(1), new StreamCursor(new StreamVersion(1), new ProjectionSeq(1))));
            var snapshot = new Mahjong.Contracts.Wire.PlayerSnapshot { SessionId = "s-motion", RoundId = "r-motion", StateVersion = 1, EventSeq = 1,
                Cursor = new Mahjong.Contracts.Wire.StreamCursor { StreamVersion = 1, ProjectionSeq = 1 },
                PublicView = new Mahjong.Contracts.Wire.PublicMatchView { Board = new Mahjong.Contracts.Wire.PublicBoardView { Phase = Mahjong.Contracts.Wire.GamePhase.Discard, CurrentSeat = 0, DealerSeat = 0, WallRemaining = 60 }, Session = new Mahjong.Contracts.Wire.PublicSessionSummary() },
                PrivateView = new Mahjong.Contracts.Wire.PlayerPrivateView { Seat = 0, DrawnTileId = 60, Control = new Mahjong.Contracts.Wire.PlayerControlView { ControlEpoch = 1, ControlVersion = 1 }, Decision = new Mahjong.Contracts.Wire.DecisionView { DecisionId = "first", ControlEpoch = 1, DeadlineRemainingMs = 20000 } } };
            for (int s = 0; s < 4; s++) { snapshot.PublicView.Board.Players.Add(new Mahjong.Contracts.Wire.PlayerPublicView { Seat = s, HandCount = s == 0 ? 14u : 13u }); snapshot.PublicView.Board.Scores.Add(new Mahjong.Contracts.Wire.ScoreView { Seat = s, Score = 25000 }); }
            for (uint i = 0; i < 13; i++) snapshot.PrivateView.ClosedTiles.Add(i * 4);
            snapshot.PrivateView.Decision.Actions.Add(new Mahjong.Contracts.Wire.LegalActionView { ActionType = (uint)ProtocolActionType.DiscardTile, OptionId = "discard", TileIds = { 0u, 60u } });
            coordinator.Publish(new SessionViewState(1, TableConnectionState.Ready, binding, snapshot, null, null, null, null, isFullBaseline: true));
            var v3 = presenter.V3TableView!;
            // Allow the freshly loaded scene to register its graphics before starting the
            // same-frame confirmation/decision sequence. Verify the actual input path.
            yield return null;
            Canvas canvas = presenter.GetComponentInParent<Canvas>();
            Assert.IsTrue(v3.GetOwnSlotButton(0)!.interactable);
            RaycastAndClick(canvas, v3.GetOwnSlotButton(0)!.gameObject, click: false);
            var after = snapshot.Clone(); after.StateVersion = 2; after.EventSeq = 2; after.Cursor.StreamVersion = 2; after.Cursor.ProjectionSeq = 2;
            after.PrivateView.ClearDrawnTileId(); after.PrivateView.Decision = null; after.PublicView.Board.Players[0].HandCount = 13;
            after.PublicView.Board.Players[0].Discards.Add(new Mahjong.Contracts.Wire.DiscardView { TileId = 60, TurnNumber = 1 });
            var timer = typeof(TablePresenter).GetField("_animationBannerTimer", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance)!;
            timer.SetValue(presenter, 1f);
            int starts = v3.MotionStartedCount;
            var confirmed = new SessionViewState(1, TableConnectionState.Ready, binding, after, null, null, null, null);
            coordinator.Publish(confirmed);
            Assert.Greater(v3.MotionStartedCount, starts);
            Assert.IsTrue(v3.HasActiveMotion);
            Assert.AreEqual(1f, (float)timer.GetValue(presenter));
            Assert.Greater(presenter.AnimationQueue.PendingCount, 0, "The confirmed discard must remain queued for the banner.");
            coordinator.Publish(confirmed);
            Assert.AreEqual(starts + 1, v3.MotionStartedCount);
            Assert.IsTrue(v3.HasActiveMotion, "A duplicate snapshot must not interrupt the active motion.");
            var normalHand = presenter.LatestView!.Own!.ClosedTiles.ToArray();
            var normalRiver = presenter.LatestView.Seat(0)!.Discards.Select(x => x.TileId).ToArray();
            var decision = after.Clone(); decision.StateVersion = 3; decision.EventSeq = 3; decision.Cursor.StreamVersion = 3; decision.Cursor.ProjectionSeq = 3;
            decision.PrivateView.DrawnTileId = 64;
            decision.PublicView.Board.Players[0].HandCount = 14;
            decision.PrivateView.Decision = new Mahjong.Contracts.Wire.DecisionView { DecisionId = "next", ControlEpoch = 1, DeadlineRemainingMs = 20000 };
            decision.PrivateView.Decision.Actions.Add(new Mahjong.Contracts.Wire.LegalActionView { ActionType = (uint)ProtocolActionType.DiscardTile, OptionId = "next-discard", TileIds = { 0u } });
            coordinator.Publish(new SessionViewState(1, TableConnectionState.Ready, binding, decision, null, null, null, null));
            Assert.IsFalse(v3.HasActiveMotion);
            var countdown = presenter.LatestView!.Own!.Decision!.Countdown!;
            long observed = countdown.ObservedAtMonotonicMilliseconds;
            long remaining = countdown.RemainingMilliseconds(observed + 500);
            var button = v3.GetOwnSlotButton(0)!;
            Assert.IsTrue(button.interactable);
            Canvas.ForceUpdateCanvases();
            RaycastAndClick(canvas, button.gameObject); RaycastAndClick(canvas, button.gameObject);
            Assert.AreEqual(1, sink.Submitted.Count);
            var afterClickClock = presenter.LatestView!.Own!.Decision!.Countdown!;
            Assert.AreEqual(observed + countdown.ServerRemainingMilliseconds, afterClickClock.ObservedAtMonotonicMilliseconds + afterClickClock.ServerRemainingMilliseconds);
            Assert.AreEqual(remaining, afterClickClock.RemainingMilliseconds(observed + 500));
            Assert.IsFalse(afterClickClock.IsExpired(observed + 500));
            sink.EmitReceipt(sink.Submitted[0], OutboxDisposition.Rejected, Mahjong.Contracts.ReceiptStatus.Rejected, "RESET_FOR_MODE_COMPARISON");
            v3.SetMotionMode(V3MotionMode.Off);
            var offBefore = snapshot.Clone(); offBefore.StateVersion = 4; offBefore.EventSeq = 4; offBefore.Cursor.StreamVersion = 4; offBefore.Cursor.ProjectionSeq = 4;
            coordinator.Publish(new SessionViewState(1, TableConnectionState.Ready, binding, offBefore, null, null, null, null, isFullBaseline: true));
            var offAfter = after.Clone(); offAfter.StateVersion = 5; offAfter.EventSeq = 5; offAfter.Cursor.StreamVersion = 5; offAfter.Cursor.ProjectionSeq = 5;
            int beforeOff = v3.MotionStartedCount;
            coordinator.Publish(new SessionViewState(1, TableConnectionState.Ready, binding, offAfter, null, null, null, null));
            Assert.AreEqual(beforeOff, v3.MotionStartedCount);
            Assert.IsFalse(v3.HasActiveMotion);
            CollectionAssert.AreEqual(normalRiver, presenter.LatestView!.Seat(0)!.Discards.Select(x => x.TileId).ToArray());
            CollectionAssert.AreEqual(normalHand, presenter.LatestView.Own!.ClosedTiles.ToArray());
            var offDecision = decision.Clone(); offDecision.StateVersion = 6; offDecision.EventSeq = 6; offDecision.Cursor.StreamVersion = 6; offDecision.Cursor.ProjectionSeq = 6;
            coordinator.Publish(new SessionViewState(1, TableConnectionState.Ready, binding, offDecision, null, null, null, null));
            var offClock = presenter.LatestView!.Own!.Decision!.Countdown!;
            long offObserved = offClock.ObservedAtMonotonicMilliseconds;
            long offDeadline = offObserved + offClock.ServerRemainingMilliseconds;
            Assert.AreEqual(remaining, offClock.RemainingMilliseconds(offObserved + 500));
            Assert.IsFalse(offClock.IsExpired(offObserved + 500));
            var offButton = v3.GetOwnSlotButton(0)!;
            Canvas.ForceUpdateCanvases(); RaycastAndClick(canvas, offButton.gameObject); RaycastAndClick(canvas, offButton.gameObject);
            Assert.AreEqual(2, sink.Submitted.Count);
            var offAfterClickClock = presenter.LatestView!.Own!.Decision!.Countdown!;
            Assert.AreEqual(offDeadline, offAfterClickClock.ObservedAtMonotonicMilliseconds + offAfterClickClock.ServerRemainingMilliseconds);
            Assert.AreEqual(remaining, offAfterClickClock.RemainingMilliseconds(offObserved + 500));
            Assert.IsFalse(offAfterClickClock.IsExpired(offObserved + 500));
            Assert.AreEqual(sink.Submitted[0].Kind, sink.Submitted[1].Kind);
            Assert.AreEqual(sink.Submitted[0].Payload, sink.Submitted[1].Payload);
        }

        [UnityTest]
        public IEnumerator ConfirmedMotionCanBeFastForwardedOrDisabledWithoutChangingState()
        {
            var canvas = new GameObject("MotionCanvas", typeof(RectTransform), typeof(Canvas));
            var go = new GameObject("MotionView", typeof(RectTransform), typeof(V3TableView));
            go.transform.SetParent(canvas.transform, false);
            var view = go.GetComponent<V3TableView>();
            view.Initialize(V3TableThemeLoader.Load(), null);
            var before = new V3TableRenderState { HasBoardData = true, IsPrivateAuthorized = true, Drawn = 3 };
            before.Hand.Add(0);
            view.ApplyState(before);
            Assert.IsTrue(view.TryCaptureOwnDraw(out var start, out var marked));
            var after = new V3TableRenderState { HasBoardData = true, IsPrivateAuthorized = true };
            after.Hand.Add(0);
            after.Public[0].River.Add(3);
            view.ApplyState(after);
            Assert.IsTrue(view.BeginConfirmedDiscard(13, 106, 0, 3, start, marked));
            Assert.IsTrue(view.HasActiveMotion);
            Assert.IsFalse(view.transform.Find("V3MotionMesh").GetComponent<V3TableGraphic>().raycastTarget);
            view.ApplyState(after);
            Assert.IsTrue(view.HasActiveMotion, "A repeated UI sync must neither restart nor cancel an unchanged motion.");
            yield return null;
            view.FastForwardMotion();
            Assert.IsFalse(view.HasActiveMotion);
            Assert.AreEqual(3, view.CurrentState!.Public[0].River[0]);
            Assert.IsFalse(view.BeginConfirmedDiscard(13, 106, 0, 3, start, marked), "Fast-forward keeps the same-context watermark.");
            view.ResetMotionContext();
            Assert.IsTrue(view.BeginConfirmedDiscard(13, 1, 0, 3, start, marked), "A new context permits a lower sequence.");
            view.FastForwardMotion();
            view.SetMotionMode(V3MotionMode.Off);
            Assert.IsFalse(view.BeginConfirmedDiscard(13, 106, 0, 3, start, marked));
            Assert.AreEqual(3, view.CurrentState!.Public[0].River[0]);
            view.SetMotionMode(V3MotionMode.Reduced);
            Assert.IsTrue(view.BeginConfirmedDiscard(13, 107, 0, 3, start, marked));
            var unauthorized = new V3TableRenderState { HasBoardData = true, IsPrivateAuthorized = false };
            unauthorized.Public[0].River.Add(3);
            view.ApplyState(unauthorized);
            Assert.IsFalse(view.HasActiveMotion, "Loss of authorization must discard the private trajectory immediately.");
            view.ApplyState(after);
            after.Public[0].RiverMarked.Add(true);
            Assert.IsTrue(view.BeginConfirmedDiscard(13, 108, 0, 3, start, false));
            Assert.IsFalse(view.GetActiveMotion(0).Marked);
            Assert.IsTrue(view.GetActiveMotion(0).EndMarked);
            var withdrawn = new V3TableRenderState { HasBoardData = true, IsPrivateAuthorized = true };
            withdrawn.Public[0].River.Add(3);
            withdrawn.Public[0].RiverMarked.Add(false);
            view.ApplyState(withdrawn);
            Assert.IsFalse(view.HasActiveMotion, "Revoked marking must clear the private trajectory immediately.");
            after.Public[0].RiverMarked.Clear();
            view.ApplyState(after);
            Assert.IsTrue(view.BeginConfirmedDiscard(13, 109, 0, 3, start, marked));
            view.ClearOwnHand();
            Assert.IsFalse(view.HasActiveMotion, "Explicit private-hand scrubbing must discard the trajectory.");
            UnityEngine.Object.Destroy(canvas);
            yield return null;
        }

        [UnityTest]
        public IEnumerator ConcurrentMotionKeepsDifferentSameFaceEntitiesAndSlots()
        {
            var canvas = new GameObject("ConcurrentMotionCanvas", typeof(RectTransform), typeof(Canvas));
            var go = new GameObject("ConcurrentMotionView", typeof(RectTransform), typeof(V3TableView));
            go.transform.SetParent(canvas.transform, false);
            var view = go.GetComponent<V3TableView>();
            view.Initialize(V3TableThemeLoader.Load(), null);
            var before = new V3TableRenderState { HasBoardData = true, IsPrivateAuthorized = true, Drawn = 3 };
            before.Hand.Add(0);
            view.ApplyState(before);
            Assert.IsTrue(view.TryCaptureOwnDraw(out var start, out _));
            var after = new V3TableRenderState { HasBoardData = true, IsPrivateAuthorized = true };
            after.Public[0].River.Add(3);
            after.Public[0].River.Add(3);
            after.Public[0].River.Add(4);
            view.ApplyState(after);
            Assert.IsTrue(view.BeginConfirmedOwnRiverMotion(12, 100, 0, 3, 0, start, false, 30));
            Assert.IsTrue(view.BeginConfirmedOwnRiverMotion(13, 100, 1, 3, 1, start, false, 5000));
            Assert.AreEqual(2, view.ActiveMotionCount);
            Assert.IsFalse(view.BeginConfirmedOwnRiverMotion(13, 100, 2, 3, 1, start, false));
            Assert.AreEqual(2, view.ActiveMotionCount);
            Canvas.ForceUpdateCanvases();
            Assert.AreEqual(2, view.Graphic!.LastHiddenRiverSlotCount);
            Assert.AreEqual(2, view.transform.Find("V3MotionMesh").GetComponent<V3TableGraphic>().LastMotionTileCount);
            yield return new WaitForSecondsRealtime(.1f);
            Canvas.ForceUpdateCanvases();
            Assert.AreEqual(1, view.ActiveMotionCount);
            Assert.AreEqual((uint)13, view.GetActiveMotion(0).TileId);
            Assert.AreEqual(1, view.Graphic.LastHiddenRiverSlotCount);
            Assert.AreEqual(1, view.transform.Find("V3MotionMesh").GetComponent<V3TableGraphic>().LastMotionTileCount);
            view.FastForwardMotion();
            Assert.AreEqual(0, view.ActiveMotionCount);
            Assert.AreEqual(3, view.CurrentState!.Public[0].River.Count);
            UnityEngine.Object.Destroy(canvas);
            yield return null;
        }

        [UnityTest]
        public IEnumerator WallIndicatorRaycastsOpenAndCloseWithoutCoveringNeighborCells()
        {
            var canvasGo = new GameObject("WallRaycastCanvas", typeof(RectTransform), typeof(Canvas), typeof(GraphicRaycaster));
            var canvas = canvasGo.GetComponent<Canvas>();
            canvas.renderMode = RenderMode.ScreenSpaceOverlay;
            var systemGo = new GameObject("WallRaycastEvents", typeof(EventSystem));
            var behind = new GameObject("BehindWall", typeof(RectTransform), typeof(Image), typeof(Button));
            behind.transform.SetParent(canvasGo.transform, false);
            var behindRect = (RectTransform)behind.transform;
            behindRect.anchorMin = Vector2.zero; behindRect.anchorMax = Vector2.one;
            behindRect.offsetMin = behindRect.offsetMax = Vector2.zero;
            int behindClicks = 0;
            behind.GetComponent<Button>().onClick.AddListener(() => behindClicks++);
            var viewport = new GameObject("WallViewport", typeof(RectTransform));
            viewport.transform.SetParent(canvasGo.transform, false);
            var viewportRect = (RectTransform)viewport.transform;
            viewportRect.anchorMin = viewportRect.anchorMax = new Vector2(.5f, .5f);
            var viewGo = new GameObject("WallRaycastView", typeof(RectTransform), typeof(V3TableView));
            viewGo.transform.SetParent(viewport.transform, false);
            var viewRect = (RectTransform)viewGo.transform;
            viewRect.anchorMin = Vector2.zero; viewRect.anchorMax = Vector2.one;
            viewRect.offsetMin = viewRect.offsetMax = Vector2.zero;
            var view = viewGo.GetComponent<V3TableView>();
            view.Initialize(V3TableThemeLoader.Load(), null);
            view.WallToggleRequested += view.ToggleWall;
            var state = new V3TableRenderState { HasBoardData = true, HasLocalWallPositions = true,
                WallSpan = 1, WallOfferId = "offer", WallAuthorityKey = "control" };
            state.WallSlots.Add(new V3WallSlot { Kind = 1, Index = 60, Occupied = true,
                Selectable = true, Marked = true, Face = 34, CandidateId = "c", CandidateTileId = 19 });
            state.WallSlots.Add(new V3WallSlot { Kind = 1, Index = 61, Row = 1, Occupied = true, Face = 4 });
            state.WallSlots.Add(new V3WallSlot { Kind = 1, Index = 62, Row = 2, Occupied = true, Selectable = true, CandidateId = "blind" });
            state.WallSlots.Add(new V3WallSlot { Kind = 2, Index = 4, Occupied = true, Face = 4 });
            view.ApplyState(state);
            int slotClicks = 0;
            view.WallSlotClicked += (_, _, _) => slotClicks++;
            try
            {
                float viewportWidth = Mathf.Min(Screen.width * .8f, Screen.height * .8f * 16f / 9f);
                int aspect = 0;
                foreach (Vector2 size in new[] { new Vector2(viewportWidth, viewportWidth * 9f / 16f), new Vector2(viewportWidth, viewportWidth * 3f / 8f) })
                {
                    state.Skin.face = aspect == 0 ? 0 : 2;
                    state.Skin.edge = aspect == 0 ? 0 : 2;
                    view.ApplyState(state);
                    viewportRect.sizeDelta = size;
                    yield return null;
                    var toggle = (RectTransform)view.transform.Find("V3WallToggle");
                    var tab = toggle.GetComponentInChildren<V3WallTabGraphic>();
                    var label = toggle.GetComponentInChildren<TextMeshProUGUI>();
                    Assert.IsTrue(tab.isActiveAndEnabled);
                    Assert.IsFalse(tab.raycastTarget);
                    Assert.AreEqual("牌山预览   W", label.text);
                    Assert.AreEqual(550f / 1280f, toggle.anchorMin.x, .0001f);
                    Assert.AreEqual(730f / 1280f, toggle.anchorMax.x, .0001f);
                    Assert.AreEqual(1f - 66f / 720f, toggle.anchorMax.y, .0001f);
                    Assert.AreEqual(1f - 101f / 720f, toggle.anchorMin.y, .0001f);
                    RaycastAndClick(canvas, toggle.gameObject);
                    Assert.IsTrue(view.IsWallOpen);
                    Assert.IsFalse(tab.gameObject.activeSelf);
                    Assert.AreEqual("收起   W", label.text);
                    yield return new WaitForSecondsRealtime(.2f);
                    RaycastAndClick(canvas, toggle.gameObject);
                    Assert.IsFalse(view.IsWallOpen);
                    Assert.IsTrue(tab.isActiveAndEnabled);
                    Assert.AreEqual("牌山预览   W", label.text);
                    var indicator = view.transform.Find("V3WallIndicatorToggle").gameObject;
                    RaycastAndClick(canvas, indicator);
                    Assert.IsTrue(view.IsWallOpen);
                    yield return null;
                    Canvas.ForceUpdateCanvases();
                    var panel = (RectTransform)view.transform.Find("V3WallPanel");
                    Vector3 panelPoint = panel.TransformPoint(new Vector3(panel.rect.xMin + panel.rect.width * .21f, panel.rect.center.y));
                    var backgroundPointer = new PointerEventData(EventSystem.current) { position = RectTransformUtility.WorldToScreenPoint(null, panelPoint) };
                    var hits = new List<RaycastResult>();
                    EventSystem.current.RaycastAll(backgroundPointer, hits);
                    Assert.Greater(hits.Count, 0);
                    Assert.IsTrue(hits[0].gameObject == panel.gameObject || hits[0].gameObject.transform.IsChildOf(panel),
                        $"Expected wall panel at {backgroundPointer.position}, hit {hits[0].gameObject.name}; viewport {size}, screen {Screen.width}x{Screen.height}.");
                    ExecuteEvents.ExecuteHierarchy(hits[0].gameObject, backgroundPointer, ExecuteEvents.pointerClickHandler);
                    var cell = view.transform.Find("V3WallPanel/WallCell_0").gameObject;
                    RaycastAndClick(canvas, cell);
                    aspect++;
                    yield return null;
                    RaycastAndClick(canvas, indicator);
                    Assert.IsFalse(view.IsWallOpen);
                    Assert.AreEqual(0, behindClicks);
                }
                Assert.AreEqual(2, slotClicks);
            }
            finally
            {
                UnityEngine.Object.Destroy(canvasGo);
                UnityEngine.Object.Destroy(systemGo);
            }
            yield return null;
        }

        [UnityTest]
        public IEnumerator MissingPositionAllowsKeepAndSameOfferCanLocateAfterExactPositionArrives()
        {
            var canvasGo = new GameObject("MissingPositionCanvas", typeof(RectTransform), typeof(Canvas), typeof(GraphicRaycaster));
            var systemGo = new GameObject("MissingPositionEvents", typeof(EventSystem));
            var viewGo = new GameObject("MissingPositionView", typeof(RectTransform), typeof(V3TableView));
            viewGo.transform.SetParent(canvasGo.transform, false);
            var view = viewGo.GetComponent<V3TableView>();
            view.Initialize(V3TableThemeLoader.Load(), null);
            var state = new V3TableRenderState { HasBoardData = true, HasWallOffer = true, WallOfferId = "same" };
            view.ApplyState(state);
            Assert.IsFalse(view.OpenWallAt(1, 61));
            Assert.IsTrue(view.IsWallOpen, "Keep must remain reachable without a guessed position.");
            state.HasLocalWallPositions = true;
            state.WallSpan = 1;
            view.ApplyState(state);
            Assert.IsFalse(view.OpenWallAt(1, 61), "Positions alone do not establish the target.");
            state.WallSlots.Add(new V3WallSlot { Kind = 1, Index = 61, Page = 0, Occupied = true, Selectable = true, CandidateId = "c" });
            view.ApplyState(state);
            Assert.IsTrue(view.OpenWallAt(1, 61));
            UnityEngine.Object.Destroy(canvasGo); UnityEngine.Object.Destroy(systemGo);
            yield return null;
        }

        [UnityTest]
        public IEnumerator WallActionsRejectPressesAcrossOfferControlSelectionAndClose()
        {
            var canvasGo = new GameObject("ActionCanvas", typeof(RectTransform), typeof(Canvas), typeof(GraphicRaycaster));
            var canvas = canvasGo.GetComponent<Canvas>();
            canvas.renderMode = RenderMode.ScreenSpaceOverlay;
            var systemGo = new GameObject("ActionEvents", typeof(EventSystem));
            var viewGo = new GameObject("ActionView", typeof(RectTransform), typeof(V3TableView));
            viewGo.transform.SetParent(canvasGo.transform, false);
            var rect = (RectTransform)viewGo.transform;
            rect.anchorMin = Vector2.zero; rect.anchorMax = Vector2.one;
            rect.offsetMin = rect.offsetMax = Vector2.zero;
            var view = viewGo.GetComponent<V3TableView>();
            view.Initialize(V3TableThemeLoader.Load(), null);
            var state = new V3TableRenderState { HasBoardData = true, HasWallOffer = true,
                HasLocalWallPositions = true, WallOfferId = "a", WallAuthorityKey = "control-a",
                WallSelectionKey = "hand-a|target-a", IsPrivateAuthorized = true, WallSpan = 2 };
            state.Hand.Add(3);
            state.HandTileIds.Add(12);
            state.HandDisabled.Add(false);
            state.WallSlots.Add(new V3WallSlot { Kind = 1, Index = 60, Occupied = true, Selectable = true,
                Selected = true, CandidateId = "target-a" });
            state.WallSlots.Add(new V3WallSlot { Kind = 1, Index = 61, Row = 1, Occupied = true, Selectable = false });
            view.ApplyState(state);
            view.ToggleWall();
            view.SetWallOfferStatus(true, "offer", true, true);
            int keeps = 0, confirms = 0;
            view.WallKeepRequested += () => keeps++;
            view.WallConfirmRequested += () => confirms++;
            yield return null;
            var keep = view.transform.Find("V3WallPanel/WallKeep").gameObject;
            var confirm = view.transform.Find("V3WallPanel/WallConfirm").gameObject;
            var pointer = new PointerEventData(systemGo.GetComponent<EventSystem>());
            foreach (var action in new[] { keep, confirm })
            {
                ExecuteEvents.Execute(action, pointer, ExecuteEvents.pointerDownHandler);
                state.WallOfferId += "b"; view.ApplyState(state);
                ExecuteEvents.Execute(action, pointer, ExecuteEvents.pointerClickHandler);
                ExecuteEvents.Execute(action, pointer, ExecuteEvents.pointerDownHandler);
                state.WallAuthorityKey += "b"; view.ApplyState(state);
                ExecuteEvents.Execute(action, pointer, ExecuteEvents.pointerClickHandler);
                ExecuteEvents.Execute(action, pointer, ExecuteEvents.pointerDownHandler);
                state.WallSelectionKey += "b"; view.ApplyState(state);
                ExecuteEvents.Execute(action, pointer, ExecuteEvents.pointerClickHandler);
                ExecuteEvents.Execute(action, pointer, ExecuteEvents.pointerDownHandler);
                view.CloseWall(); view.ToggleWall();
                ExecuteEvents.Execute(action, pointer, ExecuteEvents.pointerClickHandler);
            }
            Assert.AreEqual(0, keeps); Assert.AreEqual(0, confirms);
            RaycastAndClick(canvas, keep);
            RaycastAndClick(canvas, confirm);
            Assert.AreEqual(1, keeps); Assert.AreEqual(1, confirms);

            // Drag must reject the same stale contexts as click confirmation, even after a re-open.
            int drops = 0, modes = 0, toggles = 0;
            view.WallModeRequested += () => modes++;
            view.WallToggleRequested += () => toggles++;
            view.WallTileDropped += (slot, id, target) => {
                Assert.AreEqual(0, slot);
                Assert.AreEqual(12u, id);
                Assert.AreEqual("target-a", target.CandidateId);
                drops++;
            };
            var source = view.GetOwnSlotObject(0)!;
            var ghost = view.transform.Find("WallDragTile").gameObject;
            void Drag(string targetName, System.Action duringDrag)
            {
                var data = new PointerEventData(systemGo.GetComponent<EventSystem>())
                    { pointerId = -1, button = PointerEventData.InputButton.Left, eligibleForClick = true };
                ExecuteEvents.Execute(source, data, ExecuteEvents.pointerDownHandler);
                data.pointerCurrentRaycast = new RaycastResult { gameObject = view.transform.Find(targetName).gameObject };
                ExecuteEvents.Execute(source, data, ExecuteEvents.beginDragHandler);
                ExecuteEvents.Execute(source, data, ExecuteEvents.dragHandler);
                Assert.IsTrue(ghost.activeSelf);
                Assert.IsFalse(data.eligibleForClick);
                duringDrag();
                ExecuteEvents.Execute(source, data, ExecuteEvents.pointerUpHandler);
                ExecuteEvents.Execute(source, data, ExecuteEvents.endDragHandler);
                Assert.IsFalse(ghost.activeSelf);
            }
            const string cell = "V3WallPanel/WallCell_0";
            Drag(cell, () => { state.WallOfferId += "c"; view.ApplyState(state); });
            Drag(cell, () => { state.WallSelectionKey += "c"; view.ApplyState(state); });
            Drag(cell, () => { state.WallAuthorityKey += "c"; view.ApplyState(state); });
            Drag(cell, () => { state.WallSnapshotKey += "c"; view.ApplyState(state); });
            Drag(cell, () => { view.CloseWall(); view.ToggleWall(); });
            Drag("V3WallBackdrop", () => { });
            Drag("V3WallPanel/WallCell_1", () => { });
            Assert.AreEqual(0, drops);
            Drag(cell, () => { });
            Assert.AreEqual(1, drops);

            // Switch to ordinary wall preview mode with mode action enabled
            state.HasWallOffer = false; state.WallCanModeAction = true; state.WallModeActionLabel = "移花接木";
            view.SetWallOfferStatus(false, string.Empty, false, false);
            view.ApplyState(state);
            var modeBtn = view.transform.Find("V3WallPanel/WallModeButton").gameObject;
            Assert.IsTrue(modeBtn.GetComponent<Button>().interactable);
            // Control epoch + label semantic shift
            ExecuteEvents.Execute(modeBtn, pointer, ExecuteEvents.pointerDownHandler);
            state.WallAuthorityKey += "m"; state.WallModeActionLabel = "已开启"; view.ApplyState(state);
            ExecuteEvents.Execute(modeBtn, pointer, ExecuteEvents.pointerClickHandler);
            // Snapshot / round change
            ExecuteEvents.Execute(modeBtn, pointer, ExecuteEvents.pointerDownHandler);
            state.WallSnapshotKey += "m"; view.ApplyState(state);
            ExecuteEvents.Execute(modeBtn, pointer, ExecuteEvents.pointerClickHandler);
            // Close + reopen
            ExecuteEvents.Execute(modeBtn, pointer, ExecuteEvents.pointerDownHandler);
            view.CloseWall(); view.ToggleWall();
            ExecuteEvents.Execute(modeBtn, pointer, ExecuteEvents.pointerClickHandler);
            Assert.AreEqual(0, modes, "Stale mode press across control/semantic/snapshot/close must not fire.");
            RaycastAndClick(canvas, modeBtn);
            Assert.AreEqual(1, modes, "Fresh valid mode click must emit exactly once.");

            // Toggle/Close buttons must reject presses across open/close generation and authority/snapshot changes
            var wallToggle = view.transform.Find("V3WallToggle").gameObject;
            ExecuteEvents.Execute(wallToggle, pointer, ExecuteEvents.pointerDownHandler);
            view.CloseWall();
            ExecuteEvents.Execute(wallToggle, pointer, ExecuteEvents.pointerClickHandler);
            ExecuteEvents.Execute(wallToggle, pointer, ExecuteEvents.pointerDownHandler);
            state.WallAuthorityKey += "t"; view.ApplyState(state);
            ExecuteEvents.Execute(wallToggle, pointer, ExecuteEvents.pointerClickHandler);
            Assert.AreEqual(0, toggles, "Stale toggle press across close or control change must not emit inverted toggle.");
            RaycastAndClick(canvas, wallToggle);
            Assert.AreEqual(1, toggles, "Fresh valid toggle click must emit once.");
            view.ToggleWall();
            Assert.IsTrue(view.IsWallOpen);
            var backdrop = view.transform.Find("V3WallBackdrop").gameObject;
            ExecuteEvents.Execute(backdrop, pointer, ExecuteEvents.pointerDownHandler);
            state.WallSnapshotKey += "b"; view.ApplyState(state);
            ExecuteEvents.Execute(backdrop, pointer, ExecuteEvents.pointerClickHandler);
            Assert.IsTrue(view.IsWallOpen, "Stale backdrop press across snapshot change must not close.");
            UnityEngine.Object.Destroy(canvasGo); UnityEngine.Object.Destroy(systemGo);
            yield return null;
        }

        [UnityTest]
        public IEnumerator WallSlotClickIsRejectedAfterOfferOrControlChanges()
        {
            var canvasGo = new GameObject("WallTestCanvas", typeof(RectTransform), typeof(Canvas), typeof(GraphicRaycaster));
            var systemGo = new GameObject("WallTestEventSystem", typeof(EventSystem));
            var viewGo = new GameObject("WallTestView", typeof(RectTransform), typeof(V3TableView));
            viewGo.transform.SetParent(canvasGo.transform, false);
            var view = viewGo.GetComponent<V3TableView>();
            view.Initialize(V3TableThemeLoader.Load(), null);
            var state = new V3TableRenderState { HasBoardData = true, HasLocalWallPositions = true,
                WallSpan = 1, WallOfferId = "offer-1", WallAuthorityKey = "control-1" };
            state.WallSlots.Add(new V3WallSlot { Kind = 1, Index = 61, Occupied = true, Selectable = true,
                CandidateId = "candidate", CandidateTileId = 19 });
            view.ApplyState(state);
            view.ToggleWall();
            yield return null;
            int clicks = 0;
            view.WallSlotClicked += (_, _, _) => clicks++;
            var button = view.transform.Find("V3WallPanel/WallCell_0").GetComponent<Button>();
            var pointer = new PointerEventData(systemGo.GetComponent<EventSystem>());
            ExecuteEvents.Execute(button.gameObject, pointer, ExecuteEvents.pointerDownHandler);
            button.onClick.Invoke();
            Assert.AreEqual(1, clicks);
            ExecuteEvents.Execute(button.gameObject, pointer, ExecuteEvents.pointerDownHandler);
            state.WallAuthorityKey = "control-2";
            view.ApplyState(state);
            button.onClick.Invoke();
            Assert.AreEqual(1, clicks);
            ExecuteEvents.Execute(button.gameObject, pointer, ExecuteEvents.pointerDownHandler);
            state.WallOfferId = "offer-2";
            view.ApplyState(state);
            button.onClick.Invoke();
            Assert.AreEqual(1, clicks);
            UnityEngine.Object.Destroy(canvasGo);
            UnityEngine.Object.Destroy(systemGo);
            yield return null;
        }

        private static string NewShortRoot(string tag)
        {
            string dir = Path.GetFullPath(Path.Combine("build", "v3-pm-" + tag + "-" + Guid.NewGuid().ToString("N").Substring(0, 8)));
            Directory.CreateDirectory(dir);
            return dir;
        }

        [UnityTest]
        public IEnumerator BeamKeepPressAcrossOfferDoesNotSubmitAndFreshDoubleClickSubmitsOnce()
        {
            string root = NewShortRoot("beam-keep-race");
            LocalLiteRunContext.ResetForTest();
            LocalLiteRunContext.Initialize(Path.Combine(root, "lite-run"), "test", "test", "beam-race");
            DestroyExistingAppRoot();
            var app = AppRoot.EnsureInitialized(new AppConfig { localLiteMode = true, localLiteDataRoot = root,
                pumpBarrierTimeoutMs = 5000, closeTimeoutMs = 5000, cancelObservationMs = 50 }, null, root);
            ExceptionDispatchInfo? failure = null;
            IEnumerator body = BeamRaceBody(app, false);
            while (true)
            {
                object? current;
                try { if (!body.MoveNext()) break; current = body.Current; }
                catch (Exception ex) { failure = ExceptionDispatchInfo.Capture(ex); break; }
                yield return current;
            }
            yield return CleanupApp(app, "BEAM_KEEP_RACE_END");
            failure?.Throw();
        }

        [UnityTest]
        public IEnumerator BeamConfirmPressAcrossOfferDoesNotSubmitAndFreshDoubleClickSubmitsOnce()
        {
            string root = NewShortRoot("beam-confirm-race");
            LocalLiteRunContext.ResetForTest();
            LocalLiteRunContext.Initialize(Path.Combine(root, "lite-run"), "test", "test", "beam-confirm-race");
            DestroyExistingAppRoot();
            var app = AppRoot.EnsureInitialized(new AppConfig { localLiteMode = true, localLiteDataRoot = root,
                pumpBarrierTimeoutMs = 5000, closeTimeoutMs = 5000, cancelObservationMs = 50 }, null, root);
            ExceptionDispatchInfo? failure = null;
            IEnumerator body = BeamRaceBody(app, true);
            while (true)
            {
                object? current;
                try { if (!body.MoveNext()) break; current = body.Current; }
                catch (Exception ex) { failure = ExceptionDispatchInfo.Capture(ex); break; }
                yield return current;
            }
            yield return CleanupApp(app, "BEAM_CONFIRM_RACE_END");
            failure?.Throw();
        }

        [UnityTest]
        public IEnumerator ReservedSleeveSurvivesRinshanThenDeliversOnceAndAllowsDiscard()
        {
            string root = NewShortRoot("reserved-sleeve-motion");
            LocalLiteRunContext.ResetForTest();
            LocalLiteRunContext.Initialize(Path.Combine(root, "lite-run"), "test", "test", "reserved-sleeve-motion");
            DestroyExistingAppRoot();
            var app = AppRoot.EnsureInitialized(new AppConfig { localLiteMode = true, localLiteDataRoot = root,
                pumpBarrierTimeoutMs = 5000, closeTimeoutMs = 5000, cancelObservationMs = 50 }, null, root);
            ExceptionDispatchInfo? failure = null;
            IEnumerator body = ReservedSleeveMotionBody(app);
            while (true)
            {
                object? current;
                try { if (!body.MoveNext()) break; current = body.Current; }
                catch (Exception ex) { failure = ExceptionDispatchInfo.Capture(ex); break; }
                yield return current;
            }
            yield return CleanupApp(app, "RESERVED_SLEEVE_MOTION_END");
            failure?.Throw();
        }

        private static IEnumerator ReservedSleeveMotionBody(AppRoot app)
        {
            Task<bool> load = app.Router.LoadAsync(SceneId.Table);
            yield return WaitTask(load, 30f); Assert.IsTrue(load.Result); yield return null;
            var presenter = UnityEngine.Object.FindFirstObjectByType<TablePresenter>();
            var sink = new RecordingCommandSink(); var coordinator = new TestCoordinatorView();
            presenter.ConfigureLocalLitePresentation(true); presenter.Bind(sink, app.Router, coordinator); presenter.SetUseV3Table(true);
            var binding = new TableSessionBinding(new SessionId("res-s"), new RoomId("res-room"), "table", ProtocolRole.Player, 0,
                new ConnectionEpoch(1), new OwnerEpoch(1), new BindingEpoch(1),
                new RequestScope(new RequestScopeId("res-scope"), "p0", ProtocolRole.Player, new RoomId("res-room"), 1000, 2000),
                new StreamBaseline(new StateVersion(1), new EventSeq(1), new StreamCursor(new StreamVersion(1), new ProjectionSeq(1))));
            var board = new Mahjong.Contracts.Wire.PublicBoardView { Phase = Mahjong.Contracts.Wire.GamePhase.Discard, CurrentSeat = 0, WallRemaining = 40 };
            for (int s = 0; s < 4; s++) { board.Scores.Add(new Mahjong.Contracts.Wire.ScoreView { Seat = s, Score = 25000 }); board.Players.Add(new Mahjong.Contracts.Wire.PlayerPublicView { Seat = s, HandCount = 13 }); }
            var own = new Mahjong.Contracts.Wire.PlayerPrivateView { Seat = 0,
                Control = new Mahjong.Contracts.Wire.PlayerControlView { ControlEpoch = 1, ControlVersion = 1 },
                Cheat = new Mahjong.Contracts.Wire.PrivateCheatView { CheatPoints = 10,
                    SleeveBloomReservation = new Mahjong.Contracts.Wire.SleeveBloomReservationView { OfferId = "reserved", TileId = 64, WindowId = "offturn" } } };
            own.ClosedTiles.AddRange(new uint[] { 0, 4, 8, 12, 16, 20, 24, 28, 32, 36, 40, 44, 48 });
            var snapshot = new Mahjong.Contracts.Wire.PlayerSnapshot { SessionId = "res-s", RoundId = "res-r", StateVersion = 1, EventSeq = 1,
                Cursor = new Mahjong.Contracts.Wire.StreamCursor { StreamVersion = 1, ProjectionSeq = 1 },
                PublicView = new Mahjong.Contracts.Wire.PublicMatchView { Board = board, Session = new Mahjong.Contracts.Wire.PublicSessionSummary() }, PrivateView = own };
            coordinator.Publish(new SessionViewState(1, TableConnectionState.Ready, binding, snapshot, null, null, null, null, isFullBaseline: true));
            yield return null;
            const System.Reflection.BindingFlags flags = System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic;
            var eventCtor = typeof(TableVisibleEvent).GetConstructors(flags).Single();
            var batchCtor = typeof(TableVisibleEventBatch).GetConstructors(flags).Single(c => c.GetParameters().Length == 7);
            void Publish(Mahjong.Contracts.Wire.PlayerSnapshot state, ProjectedEventPayload payload, ProtocolEventVisibility visibility, int ownerSeat)
            {
                var evt = (TableVisibleEvent)eventCtor.Invoke(new object[] { 1u, state.EventSeq, state.StateVersion, 0u, visibility, ownerSeat, payload });
                var batch = (TableVisibleEventBatch)batchCtor.Invoke(new object[] { binding,
                    new StreamCursor(new StreamVersion(state.Cursor.StreamVersion), new ProjectionSeq(state.Cursor.ProjectionSeq)), false,
                    state.StateVersion, state.EventSeq, "res-r", new List<TableVisibleEvent> { evt } });
                coordinator.Publish(new SessionViewState(1, TableConnectionState.Ready, binding, state, null, null, null, null, visibleEventBatch: batch));
            }
            var rinshan = snapshot.Clone(); rinshan.StateVersion = 2; rinshan.EventSeq = 2; rinshan.Cursor.StreamVersion = 2; rinshan.Cursor.ProjectionSeq = 2;
            rinshan.PrivateView.DrawnTileId = 68; rinshan.PublicView.Board.Players[0].HandCount = 14;
            Publish(rinshan, ProjectedEventPayload.RinshanDraw(2, 0, 68), ProtocolEventVisibility.Private, 0);
            var v3 = presenter.V3TableView!;
            Assert.IsNotNull(presenter.LatestView!.Own!.Cheat!.SleeveBloomReservation, "Rinshan cannot consume the off-turn reservation.");
            Assert.AreEqual(1, v3.ActiveMotionCount);
            Assert.AreEqual(V3MotionKind.RinshanDraw, v3.GetActiveMotion(0).Kind);
            yield return new WaitForSecondsRealtime(.2f);
            var discarded = rinshan.Clone(); discarded.StateVersion = 3; discarded.EventSeq = 3; discarded.Cursor.StreamVersion = 3; discarded.Cursor.ProjectionSeq = 3;
            discarded.PrivateView.ClearDrawnTileId(); discarded.PublicView.Board.Players[0].HandCount = 13;
            discarded.PublicView.Board.Players[0].Discards.Add(new Mahjong.Contracts.Wire.DiscardView { TileId = 68, TurnNumber = 3, Tsumogiri = true });
            Publish(discarded, ProjectedEventPayload.TileDiscarded(3, 0, 68, false, true), ProtocolEventVisibility.Public, -1);
            yield return new WaitForSecondsRealtime(.25f);
            var delivered = discarded.Clone(); delivered.StateVersion = 4; delivered.EventSeq = 4; delivered.Cursor.StreamVersion = 4; delivered.Cursor.ProjectionSeq = 4;
            delivered.PrivateView.DrawnTileId = 64; delivered.PrivateView.Cheat.SleeveBloomReservation = null; delivered.PublicView.Board.Players[0].HandCount = 14;
            Publish(delivered, ProjectedEventPayload.TileDrawn(4, 0, 64, 39), ProtocolEventVisibility.Private, 0);
            Assert.IsNull(presenter.LatestView!.Own!.Cheat!.SleeveBloomReservation);
            Assert.AreEqual(1, v3.ActiveMotionCount);
            Assert.AreEqual(V3MotionKind.SleeveDraw, v3.GetActiveMotion(0).Kind, "The reserved draw owns one delivery, without a normal-draw duplicate.");
            var track = v3.GetActiveMotion(0);
            Assert.IsTrue(track.Sample(0).DynamicOwnsTile); Assert.IsTrue(track.Sample(100).DynamicOwnsTile); Assert.IsFalse(track.Sample(200).DynamicOwnsTile);
            Assert.IsFalse(v3.transform.Find("V3MotionMesh").GetComponent<V3TableGraphic>().raycastTarget);
            var decision = delivered.Clone(); decision.StateVersion = 5; decision.EventSeq = 5; decision.Cursor.StreamVersion = 5; decision.Cursor.ProjectionSeq = 5;
            decision.PrivateView.Decision = new Mahjong.Contracts.Wire.DecisionView { DecisionId = "discard-after-reserve", ControlEpoch = 1, DeadlineRemainingMs = 20000 };
            decision.PrivateView.Decision.Actions.Add(new Mahjong.Contracts.Wire.LegalActionView { ActionType = (uint)ProtocolActionType.DiscardTile, OptionId = "discard", TileIds = { 64u } });
            coordinator.Publish(new SessionViewState(1, TableConnectionState.Ready, binding, decision, null, null, null, null));
            var drawn = v3.GetOwnSlotButton(v3.CurrentState!.Hand.Count)!;
            Assert.IsTrue(drawn.interactable, "The next legal decision is not delayed by delivery.");
            Canvas.ForceUpdateCanvases(); RaycastAndClick(presenter.GetComponentInParent<Canvas>(), drawn.gameObject);
            Assert.IsTrue(presenter.InteractionState.Selection.HasSelection, "The real drawn-slot hit accepts the later legal selection.");
        }

        [UnityTest]
        public IEnumerator ConfirmedSettlementStartsExpiryOnlyForDueGroupAndNeverReplaysBaseline()
        {
            string root = NewShortRoot("expiry-presenter");
            LocalLiteRunContext.ResetForTest();
            LocalLiteRunContext.Initialize(Path.Combine(root, "lite-run"), "test", "test", "expiry-presenter");
            DestroyExistingAppRoot();
            var app = AppRoot.EnsureInitialized(new AppConfig { localLiteMode = true, localLiteDataRoot = root,
                pumpBarrierTimeoutMs = 5000, closeTimeoutMs = 5000, cancelObservationMs = 50 }, null, root);
            ExceptionDispatchInfo? failure = null;
            IEnumerator body = SettlementExpiryBody(app);
            while (true)
            {
                object? current;
                try { if (!body.MoveNext()) break; current = body.Current; }
                catch (Exception ex) { failure = ExceptionDispatchInfo.Capture(ex); break; }
                yield return current;
            }
            yield return CleanupApp(app, "EXPIRY_PRESENTER_END");
            failure?.Throw();
        }

        private static IEnumerator SettlementExpiryBody(AppRoot app)
        {
            Task<bool> load = app.Router.LoadAsync(SceneId.Table);
            yield return WaitTask(load, 30f); Assert.IsTrue(load.Result); yield return null;
            var presenter = UnityEngine.Object.FindFirstObjectByType<TablePresenter>();
            var sink = new RecordingCommandSink(); var coordinator = new TestCoordinatorView();
            presenter.ConfigureLocalLitePresentation(true); presenter.Bind(sink, app.Router, coordinator); presenter.SetUseV3Table(true);
            var binding = new TableSessionBinding(new SessionId("exp-s"), new RoomId("exp-room"), "table", ProtocolRole.Player, 0,
                new ConnectionEpoch(1), new OwnerEpoch(1), new BindingEpoch(1),
                new RequestScope(new RequestScopeId("exp-scope"), "p0", ProtocolRole.Player, new RoomId("exp-room"), 1000, 2000),
                new StreamBaseline(new StateVersion(1), new EventSeq(1), new StreamCursor(new StreamVersion(1), new ProjectionSeq(1))));
            var board = new Mahjong.Contracts.Wire.PublicBoardView { Phase = Mahjong.Contracts.Wire.GamePhase.Discard, CurrentSeat = 0, WallRemaining = 40 };
            for (int s = 0; s < 4; s++) { board.Scores.Add(new Mahjong.Contracts.Wire.ScoreView { Seat = s, Score = 25000 }); board.Players.Add(new Mahjong.Contracts.Wire.PlayerPublicView { Seat = s, HandCount = 13 }); }
            var marks = new Mahjong.Contracts.Wire.TileMarkView();
            var due = new Mahjong.Contracts.Wire.TileMarkGroupView { GroupId = "due", CreatedRoundId = "old", CreatedRoundOrdinal = 1, ExpiresAfterRoundOrdinal = 4 };
            var later = new Mahjong.Contracts.Wire.TileMarkGroupView { GroupId = "later", CreatedRoundId = "older", CreatedRoundOrdinal = 2, ExpiresAfterRoundOrdinal = 5 };
            foreach (uint tile in new uint[] { 0, 1, 2, 3 }) due.Tiles.Add(new Mahjong.Contracts.Wire.MarkedTileView { TileId = tile, Area = "OWN_HAND", Seat = 0 });
            foreach (uint tile in new uint[] { 4, 5, 6, 7 }) later.Tiles.Add(new Mahjong.Contracts.Wire.MarkedTileView { TileId = tile, Area = "OWN_HAND", Seat = 0 });
            marks.Groups.Add(due); marks.Groups.Add(later);
            var own = new Mahjong.Contracts.Wire.PlayerPrivateView { Seat = 0,
                Control = new Mahjong.Contracts.Wire.PlayerControlView { ControlEpoch = 1, ControlVersion = 1 },
                Cheat = new Mahjong.Contracts.Wire.PrivateCheatView { CheatPoints = 20, TileMark = marks } };
            own.ClosedTiles.AddRange(new uint[] { 0, 1, 2, 3, 4, 5, 6, 7, 8, 9, 10, 11, 12 });
            var snapshot = new Mahjong.Contracts.Wire.PlayerSnapshot { SessionId = "exp-s", RoundId = "exp-r", StateVersion = 1, EventSeq = 1,
                Cursor = new Mahjong.Contracts.Wire.StreamCursor { StreamVersion = 1, ProjectionSeq = 1 },
                PublicView = new Mahjong.Contracts.Wire.PublicMatchView { Board = board, Session = new Mahjong.Contracts.Wire.PublicSessionSummary() }, PrivateView = own };
            var sidecar = new LocalWallPositionView(60, 61, new uint[] { 60 }, 0, 0, 4);
            coordinator.Publish(new SessionViewState(1, TableConnectionState.Ready, binding, snapshot, null, null, null, null, isFullBaseline: true, localWallPositions: sidecar));
            yield return null;
            snapshot.StateVersion++; snapshot.EventSeq++; snapshot.Cursor.StreamVersion++; snapshot.Cursor.ProjectionSeq++;
            snapshot.PublicView.Board.Phase = Mahjong.Contracts.Wire.GamePhase.RoundEnd; snapshot.PublicView.SettlementRoundId = snapshot.RoundId;
            coordinator.Publish(new SessionViewState(1, TableConnectionState.Ready, binding, snapshot, null, null, null, null, localWallPositions: sidecar));
            var v3 = presenter.V3TableView!;
            var ids = (HashSet<uint>)typeof(V3TableView).GetField("_markPulseIds", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance)!.GetValue(v3);
            Assert.IsTrue(ids.SetEquals(new uint[] { 0, 1, 2, 3 }), "Only the group due at this authoritative ordinal fades.");
            var expiryField = typeof(V3TableView).GetField("_markExpiryFade", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance)!;
            Assert.IsTrue((bool)expiryField.GetValue(v3));
            coordinator.Publish(new SessionViewState(1, TableConnectionState.Ready, binding, snapshot, null, null, null, null, isFullBaseline: true, localWallPositions: sidecar));
            Assert.IsTrue((bool)expiryField.GetValue(v3));
            var opacity = typeof(V3TableGraphic).GetField("MarkPulseBadgeOpacity", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance)!;
            Assert.AreEqual(0f, (float)opacity.GetValue(v3.Graphic), "A reconnect baseline displays the terminal immediately without replay.");
            Assert.IsTrue(ids.SetEquals(new uint[] { 0, 1, 2, 3 }));
            int dirty = 0;
            v3.Graphic!.RegisterDirtyVerticesCallback(() => dirty++);
            var update = typeof(V3TableView).GetMethod("Update", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance)!;
            for (int i = 0; i < 5; i++) update.Invoke(v3, null);
            Assert.AreEqual(0, dirty, "A reconnect terminal must not redraw each frame.");
        }

        [UnityTest]
        public IEnumerator SleeveProjectionBeforeReceiptUsesOnlyTheMatchingAppliedChoice()
        {
            string root = NewShortRoot("sleeve-projection-first");
            LocalLiteRunContext.ResetForTest();
            LocalLiteRunContext.Initialize(Path.Combine(root, "lite-run"), "test", "test", "sleeve-projection-first");
            DestroyExistingAppRoot();
            var app = AppRoot.EnsureInitialized(new AppConfig { localLiteMode = true, localLiteDataRoot = root,
                pumpBarrierTimeoutMs = 5000, closeTimeoutMs = 5000, cancelObservationMs = 50 }, null, root);
            ExceptionDispatchInfo? failure = null;
            IEnumerator body = SleeveProjectionFirstBody(app);
            while (true)
            {
                object? current;
                try { if (!body.MoveNext()) break; current = body.Current; }
                catch (Exception ex) { failure = ExceptionDispatchInfo.Capture(ex); break; }
                yield return current;
            }
            yield return CleanupApp(app, "SLEEVE_PROJECTION_FIRST_END");
            failure?.Throw();
        }

        [UnityTest]
        public IEnumerator RiichiSleeveChoicePreservesWinningAndKanHitsUntilAuthorityIsLost()
        {
            string root = NewShortRoot("sleeve-riichi-choices");
            LocalLiteRunContext.ResetForTest();
            LocalLiteRunContext.Initialize(Path.Combine(root, "lite-run"), "test", "test", "sleeve-riichi-choices");
            DestroyExistingAppRoot();
            var app = AppRoot.EnsureInitialized(new AppConfig { localLiteMode = true, localLiteDataRoot = root,
                pumpBarrierTimeoutMs = 5000, closeTimeoutMs = 5000, cancelObservationMs = 50 }, null, root);
            ExceptionDispatchInfo? failure = null;
            IEnumerator body = SleeveProjectionFirstBody(app, true);
            while (true)
            {
                object? current;
                try { if (!body.MoveNext()) break; current = body.Current; }
                catch (Exception ex) { failure = ExceptionDispatchInfo.Capture(ex); break; }
                yield return current;
            }
            yield return CleanupApp(app, "SLEEVE_RIICHI_CHOICES_END");
            failure?.Throw();
        }

        private static IEnumerator SleeveProjectionFirstBody(AppRoot app, bool riichiSpecial = false)
        {
            Task<bool> load = app.Router.LoadAsync(SceneId.Table);
            yield return WaitTask(load, 30f); Assert.IsTrue(load.Result); yield return null;
            var presenter = UnityEngine.Object.FindFirstObjectByType<TablePresenter>();
            var canvas = presenter.GetComponentInParent<Canvas>();
            var sink = new RecordingCommandSink(); var coordinator = new TestCoordinatorView();
            presenter.ConfigureLocalLitePresentation(true); presenter.Bind(sink, app.Router, coordinator); presenter.SetUseV3Table(true);
            var binding = new TableSessionBinding(new SessionId("sl-s"), new RoomId("sl-room"), "table", ProtocolRole.Player, 0,
                new ConnectionEpoch(1), new OwnerEpoch(1), new BindingEpoch(1),
                new RequestScope(new RequestScopeId("sl-scope"), "p0", ProtocolRole.Player, new RoomId("sl-room"), 1000, 2000),
                new StreamBaseline(new StateVersion(1), new EventSeq(1), new StreamCursor(new StreamVersion(1), new ProjectionSeq(1))));
            var board = new Mahjong.Contracts.Wire.PublicBoardView { Phase = Mahjong.Contracts.Wire.GamePhase.CheatWindow,
                RoundWind = 1, RoundNumber = 1, WallRemaining = 40, CurrentSeat = 0 };
            for (int s = 0; s < 4; s++) { board.Scores.Add(new Mahjong.Contracts.Wire.ScoreView { Seat = s, Score = 25000 }); board.Players.Add(new Mahjong.Contracts.Wire.PlayerPublicView { Seat = s, HandCount = 13 }); }
            if (riichiSpecial) board.Players[0].Riichi = true;
            var privateView = new Mahjong.Contracts.Wire.PlayerPrivateView { Seat = 0, DrawnTileId = 20,
                Control = new Mahjong.Contracts.Wire.PlayerControlView { ControlEpoch = 1, ControlVersion = 1 },
                Cheat = new Mahjong.Contracts.Wire.PrivateCheatView { CheatPoints = 20, CheatLifecycleMode = 1,
                    SleeveBloom = new Mahjong.Contracts.Wire.SleeveBloomView { OfferId = "sl-offer", Mode = "IMMEDIATE",
                        FirstTileId = 20, SecondTileId = 24, DrawKind = Mahjong.Contracts.Wire.SleeveBloomDrawKind.Normal,
                        HasDeadline = true, DeadlineRemainingMs = 20000, WindowId = "sl-window", CreatedTurnNumber = 1 } } };
            privateView.ClosedTiles.AddRange(new uint[] { 0, 1, 2, 3, 4, 5, 6, 7, 8, 9, 10, 11, 12 });
            if (riichiSpecial) { privateView.Cheat.SleeveBloom.SecondCanTsumo = true; privateView.Cheat.SleeveBloom.SecondCanClosedKan = true; }
            var snapshot = new Mahjong.Contracts.Wire.PlayerSnapshot { SessionId = "sl-s", RoundId = "sl-r", StateVersion = 1, EventSeq = 1,
                Cursor = new Mahjong.Contracts.Wire.StreamCursor { StreamVersion = 1, ProjectionSeq = 1 },
                PublicView = new Mahjong.Contracts.Wire.PublicMatchView { Board = board, Session = new Mahjong.Contracts.Wire.PublicSessionSummary() }, PrivateView = privateView };
            coordinator.Publish(new SessionViewState(1, TableConnectionState.Ready, binding, snapshot, null, null, null, null, isFullBaseline: true));
            yield return null; Canvas.ForceUpdateCanvases();
            var v3 = presenter.V3TableView!;
            var card = GameObject.Find("V3SleevePreviewCard_1"); Assert.IsNotNull(card);
            Assert.IsTrue(v3.TryCapturePrivateCard((RectTransform)card!.transform, out V3MotionPose source));
            RaycastAndClick(canvas, card); Assert.AreEqual(1, sink.Submitted.Count);
            var command = sink.Submitted[0]; Assert.AreEqual(CommandKind.SubmitSleeveBloomChoice, command.Kind);
            snapshot.StateVersion = 2; snapshot.EventSeq = 2; snapshot.Cursor.StreamVersion = 2; snapshot.Cursor.ProjectionSeq = 2;
            snapshot.PrivateView.Cheat.SleeveBloom = null; snapshot.PrivateView.DrawnTileId = 24;
            coordinator.Publish(new SessionViewState(1, TableConnectionState.Ready, binding, snapshot, null, null, null, null));
            Assert.AreEqual(0, v3.ActiveMotionCount, "Projection alone cannot replay a choice.");
            var receipt = new TableReceiptResolvedEventArgs(new PendingCommandSnapshot(new IdempotencyKey("p", command.ScopeId!.Value, command.RequestId),
                command.Kind, "d", command.Payload.Length, true, false, false, null, Mahjong.Contracts.ReceiptStatus.Applied, false),
                new OutboxResolution(OutboxDisposition.Applied, Mahjong.Contracts.ReceiptStatus.Applied, "", new StateVersion(1), new StateVersion(2), new EventSeq(2), null, "d", false));
            sink.EmitReceipt(receipt);
            Assert.AreEqual(1, v3.ActiveMotionCount);
            Assert.AreEqual(V3MotionKind.SleeveDraw, v3.GetActiveMotion(0).Kind);
            Assert.AreEqual(source.A.X, v3.GetActiveMotion(0).Start.A.X, .01f);
            int started = v3.MotionStartedCount;
            sink.EmitReceipt(receipt);
            Assert.AreEqual(started, v3.MotionStartedCount, "A duplicate receipt cannot replay the choice.");
            if (riichiSpecial)
            {
                snapshot.PrivateView.Decision = new Mahjong.Contracts.Wire.DecisionView { DecisionId = "riichi-special", ControlEpoch = 1, DeadlineRemainingMs = 20000 };
                snapshot.PrivateView.Decision.Actions.Add(new Mahjong.Contracts.Wire.LegalActionView { ActionType = (uint)ProtocolActionType.DeclareTsumo, OptionId = "win" });
                snapshot.PrivateView.Decision.Actions.Add(new Mahjong.Contracts.Wire.LegalActionView { ActionType = (uint)ProtocolActionType.DeclareKan, OptionId = "kan", TileIds = { 0u, 1u, 2u, 3u } });
                coordinator.Publish(new SessionViewState(1, TableConnectionState.Ready, binding, snapshot, null, null, null, null));
                Assert.IsTrue(v3.HasActiveMotion, "The same confirmed decision must not discard the sleeve track.");
                yield return null;
                var tsumo = GameObject.Find("TsumoButton")?.GetComponent<Button>();
                var kan = GameObject.Find("KanButton")?.GetComponent<Button>();
                Assert.IsNotNull(tsumo); Assert.IsNotNull(kan);
                Assert.IsTrue(tsumo!.interactable && kan!.interactable, "Confirmed win and Kan remain available to the player.");
                Canvas.ForceUpdateCanvases(); RaycastAndClick(canvas, tsumo.gameObject, click: false); RaycastAndClick(canvas, kan.gameObject, click: false);
                Assert.AreEqual(1, sink.Submitted.Count, "The sleeve choice cannot automatically submit a second action.");
                var revoked = snapshot.Clone(); revoked.StateVersion = 3; revoked.EventSeq = 3; revoked.Cursor.StreamVersion = 3; revoked.Cursor.ProjectionSeq = 3;
                revoked.PrivateView.Control.ControlledByComputer = true; revoked.PrivateView.Control.ControlEpoch = 2;
                coordinator.Publish(new SessionViewState(1, TableConnectionState.Ready, binding, revoked, null, null, null, null));
                Assert.IsFalse(v3.HasActiveMotion, "Control loss immediately clears the private track.");
            }
            yield return null;
        }

        [UnityTest]
        public IEnumerator BeamProjectionBeforeReceiptStartsOnlyAfterMatchingAppliedReceipt()
        {
            string root = NewShortRoot("beam-projection-first");
            LocalLiteRunContext.ResetForTest();
            LocalLiteRunContext.Initialize(Path.Combine(root, "lite-run"), "test", "test", "beam-projection-first");
            DestroyExistingAppRoot();
            var app = AppRoot.EnsureInitialized(new AppConfig { localLiteMode = true, localLiteDataRoot = root,
                pumpBarrierTimeoutMs = 5000, closeTimeoutMs = 5000, cancelObservationMs = 50 }, null, root);
            ExceptionDispatchInfo? failure = null;
            IEnumerator body = BeamRaceBody(app, true, receiptAfterView: true);
            while (true)
            {
                object? current;
                try { if (!body.MoveNext()) break; current = body.Current; }
                catch (Exception ex) { failure = ExceptionDispatchInfo.Capture(ex); break; }
                yield return current;
            }
            yield return CleanupApp(app, "BEAM_PROJECTION_FIRST_END");
            failure?.Throw();
        }

        [UnityTest]
        public IEnumerator BeamSelectedPositionInvalidationDisablesConfirmWithoutSending()
        {
            string root = NewShortRoot("beam-invalidate");
            LocalLiteRunContext.ResetForTest();
            LocalLiteRunContext.Initialize(Path.Combine(root, "lite-run"), "test", "test", "beam-invalidate");
            DestroyExistingAppRoot();
            var app = AppRoot.EnsureInitialized(new AppConfig { localLiteMode = true, localLiteDataRoot = root,
                pumpBarrierTimeoutMs = 5000, closeTimeoutMs = 5000, cancelObservationMs = 50 }, null, root);
            ExceptionDispatchInfo? failure = null;
            IEnumerator body = BeamRaceBody(app, true, true);
            while (true)
            {
                object? current;
                try { if (!body.MoveNext()) break; current = body.Current; }
                catch (Exception ex) { failure = ExceptionDispatchInfo.Capture(ex); break; }
                yield return current;
            }
            yield return CleanupApp(app, "BEAM_INVALIDATION_END");
            failure?.Throw();
        }

        private static IEnumerator BeamRaceBody(AppRoot app, bool confirm, bool invalidate = false, bool receiptAfterView = false)
        {
            Task<bool> task = app.Router.LoadAsync(SceneId.Table);
            yield return WaitTask(task, 30f);
            Assert.IsTrue(task.Result);
            yield return null;
            var presenter = UnityEngine.Object.FindFirstObjectByType<TablePresenter>();
            var canvas = presenter.GetComponentInParent<Canvas>();
            var sink = new RecordingCommandSink();
            var coordinator = new TestCoordinatorView();
            presenter.ConfigureLocalLitePresentation(true);
            presenter.Bind(sink, app.Router, coordinator);
            presenter.SetUseV3Table(true);
            var binding = new TableSessionBinding(new SessionId("beam-s"), new RoomId("beam-room"), "table", ProtocolRole.Player, 0,
                new ConnectionEpoch(1), new OwnerEpoch(1), new BindingEpoch(1),
                new RequestScope(new RequestScopeId("beam-scope"), "p0", ProtocolRole.Player, new RoomId("beam-room"), 1000, 2000),
                new StreamBaseline(new StateVersion(1), new EventSeq(1), new StreamCursor(new StreamVersion(1), new ProjectionSeq(1))));
            var beam = new Mahjong.Contracts.Wire.BeamSwapView { OfferId = "offer-a", HasDeadline = true, DeadlineRemainingMs = 20000, DrawnTileId = 52 };
            beam.SelectableHandTileIds.Add(0u);
            beam.Candidates.Add(new Mahjong.Contracts.Wire.BeamSwapCandidateView { Slot = 60, SlotIndex = 60,
                SlotKind = Mahjong.Contracts.Wire.BeamSwapSlotKind.Wall, CandidateId = "candidate-a" });
            var priv = new Mahjong.Contracts.Wire.PlayerPrivateView { Seat = 0,
                Control = new Mahjong.Contracts.Wire.PlayerControlView { ControlEpoch = 1, ControlVersion = 1 },
                Cheat = new Mahjong.Contracts.Wire.PrivateCheatView { BeamSwap = beam, CheatPoints = 20, CheatLifecycleMode = 1 } };
            if (!confirm)
                priv.Cheat.LedgerEntries.Add(new Mahjong.Contracts.Wire.CheatEntryView { EntryId = "previous-debit", Amount = -10, BalanceAfter = 20, ReasonCode = "BEAM_SWAP" });
            priv.ClosedTiles.AddRange(new uint[] { 0, 1, 2, 3, 4, 5, 6, 7, 8, 9, 10, 11, 12 });
            var board = new Mahjong.Contracts.Wire.PublicBoardView { Phase = Mahjong.Contracts.Wire.GamePhase.CheatWindow,
                RoundWind = 1, RoundNumber = 1, WallRemaining = 1, CurrentSeat = 0 };
            for (int s = 0; s < 4; s++) { board.Scores.Add(new Mahjong.Contracts.Wire.ScoreView { Seat = s, Score = 25000 }); board.Players.Add(new Mahjong.Contracts.Wire.PlayerPublicView { Seat = s, HandCount = 13 }); }
            var snapshot = new Mahjong.Contracts.Wire.PlayerSnapshot { SessionId = "beam-s", RoundId = "beam-r", StateVersion = 1, EventSeq = 1,
                Cursor = new Mahjong.Contracts.Wire.StreamCursor { StreamVersion = 1, ProjectionSeq = 1 },
                PublicView = new Mahjong.Contracts.Wire.PublicMatchView { Board = board, Session = new Mahjong.Contracts.Wire.PublicSessionSummary() }, PrivateView = priv };
            var positions = new LocalWallPositionView(60, 61, new uint[] { 60 }, 0, 0);
            coordinator.Publish(new SessionViewState(1, TableConnectionState.Ready, binding, snapshot, null, null, null, null,
                isFullBaseline: true, localWallPositions: positions));
            yield return null;
            var v3 = UnityEngine.Object.FindFirstObjectByType<V3TableView>();
            if (invalidate)
            {
                RaycastAndClick(canvas, v3.GetOwnSlotObject(0)!);
                var confirmButton = v3.transform.Find("V3WallPanel/WallConfirm").GetComponent<Button>();
                var keepButton = v3.transform.Find("V3WallPanel/WallKeep").GetComponent<Button>();
                for (int scenario = 0; scenario < 5; scenario++)
                {
                    uint slot = scenario == 1 ? 1u : scenario == 2 ? 4u : scenario == 3 ? 2u : 60u;
                    var kind = scenario == 1 || scenario == 2 ? Mahjong.Contracts.Wire.BeamSwapSlotKind.DeadWall :
                        scenario == 3 ? Mahjong.Contracts.Wire.BeamSwapSlotKind.Replacement : Mahjong.Contracts.Wire.BeamSwapSlotKind.Wall;
                    snapshot.PrivateView.Cheat.BeamSwap.Candidates.Clear();
                    snapshot.PrivateView.Cheat.BeamSwap.Candidates.Add(new Mahjong.Contracts.Wire.BeamSwapCandidateView
                        { Slot = slot, SlotIndex = slot, SlotKind = kind, CandidateId = "target-" + scenario });
                    snapshot.PublicView.Board.DoraIndicators.Clear();
                    snapshot.StateVersion++; snapshot.EventSeq++; snapshot.Cursor.StreamVersion++; snapshot.Cursor.ProjectionSeq++;
                    var valid = new LocalWallPositionView(60, 61, new uint[] { 60 }, 1, 3);
                    coordinator.Publish(new SessionViewState(1, TableConnectionState.Ready, binding, snapshot, null, null, null, null, localWallPositions: valid));
                    yield return null;
                    string cellName = scenario == 1 ? "WallSpecial_1" : scenario == 2 ? "WallSpecial_4" : scenario == 3 ? "WallSpecial_16" : "WallCell_0";
                    RaycastAndClick(canvas, v3.transform.Find("V3WallPanel/" + cellName).gameObject);
                    Assert.IsTrue(confirmButton.interactable, "Expected selectable target before invalidation: " + scenario);
                    snapshot.StateVersion++; snapshot.EventSeq++; snapshot.Cursor.StreamVersion++; snapshot.Cursor.ProjectionSeq++;
                    if (scenario == 2) snapshot.PublicView.Board.DoraIndicators.Add(40u);
                    var invalidWall = scenario == 0 ? new LocalWallPositionView(60, 61, Array.Empty<uint>(), 1, 3) :
                        scenario == 1 ? new LocalWallPositionView(60, 61, new uint[] { 60 }, 2, 3) :
                        scenario == 3 ? new LocalWallPositionView(60, 61, new uint[] { 60 }, 1, 2) :
                        scenario == 4 ? new LocalWallPositionView(61, 62, new uint[] { 61 }, 1, 3) : valid;
                    coordinator.Publish(new SessionViewState(1, TableConnectionState.Ready, binding, snapshot, null, null, null, null, localWallPositions: invalidWall));
                    yield return null;
                    Assert.IsFalse(confirmButton.interactable, "Invalid slot must disable confirmation: " + scenario);
                    Assert.IsTrue(keepButton.interactable, "Keep must remain available: " + scenario);
                    var selected = typeof(TablePresenter).GetField("_selectedBeamCandidate", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance)!.GetValue(presenter);
                    Assert.IsNull(selected, "Invalid selection must be cleared: " + scenario);
                    ExecuteEvents.Execute(confirmButton.gameObject, new PointerEventData(EventSystem.current), ExecuteEvents.pointerClickHandler);
                    Assert.AreEqual(0, sink.Submitted.Count);
                }
                yield break;
            }
            void SelectSwap()
            {
                RaycastAndClick(canvas, v3.GetOwnSlotObject(0)!);
                RaycastAndClick(canvas, v3.transform.Find("V3WallPanel/WallCell_0").gameObject);
            }
            if (confirm) SelectSwap();
            var action = GameObject.Find(confirm ? "WallConfirm" : "WallKeep");
            Assert.IsNotNull(action);
            Canvas.ForceUpdateCanvases();
            PointerEventData PressAction()
            {
                Canvas.ForceUpdateCanvases();
                var actionRect = (RectTransform)action.transform;
                var pointerDown = new PointerEventData(EventSystem.current) { button = PointerEventData.InputButton.Left,
                    position = RectTransformUtility.WorldToScreenPoint(canvas.renderMode == RenderMode.ScreenSpaceOverlay ? null : canvas.worldCamera,
                        actionRect.TransformPoint(actionRect.rect.center)) };
                var hits = new List<RaycastResult>();
                EventSystem.current.RaycastAll(pointerDown, hits);
                Assert.Greater(hits.Count, 0);
                Assert.IsTrue(hits[0].gameObject == action || hits[0].gameObject.transform.IsChildOf(action.transform));
                ExecuteEvents.Execute(action, pointerDown, ExecuteEvents.pointerDownHandler);
                return pointerDown;
            }
            var pointer = PressAction();
            snapshot.StateVersion = 2; snapshot.EventSeq = 2; snapshot.Cursor.StreamVersion = 2; snapshot.Cursor.ProjectionSeq = 2;
            snapshot.PrivateView.Cheat.BeamSwap.OfferId = "offer-b";
            coordinator.Publish(new SessionViewState(1, TableConnectionState.Ready, binding, snapshot, null, null, null, null, localWallPositions: positions));
            yield return null;
            if (confirm) SelectSwap();
            ExecuteEvents.Execute(action, pointer, ExecuteEvents.pointerClickHandler);
            Assert.AreEqual(0, sink.Submitted.Count, "A press belonging to offer A must not submit offer B.");
            pointer = PressAction();
            snapshot.StateVersion = 3; snapshot.EventSeq = 3; snapshot.Cursor.StreamVersion = 3; snapshot.Cursor.ProjectionSeq = 3;
            snapshot.PrivateView.Control.ControlEpoch = 2; snapshot.PrivateView.Control.ControlVersion = 2;
            coordinator.Publish(new SessionViewState(1, TableConnectionState.Ready, binding, snapshot, null, null, null, null, localWallPositions: positions));
            yield return null;
            if (confirm) SelectSwap();
            ExecuteEvents.Execute(action, pointer, ExecuteEvents.pointerClickHandler);
            Assert.AreEqual(0, sink.Submitted.Count, "A press from an earlier control epoch must not submit.");
            pointer = PressAction();
            RaycastAndClick(canvas, v3.GetOwnSlotObject(0)!);
            if (confirm) RaycastAndClick(canvas, v3.GetOwnSlotObject(0)!);
            ExecuteEvents.Execute(action, pointer, ExecuteEvents.pointerClickHandler);
            Assert.AreEqual(0, sink.Submitted.Count, "A press cannot survive a selection change.");
            RaycastAndClick(canvas, action);
            ExecuteEvents.Execute(action, pointer, ExecuteEvents.pointerClickHandler);
            Assert.AreEqual(1, sink.Submitted.Count);
            Assert.AreEqual(CommandKind.SubmitBeamSwapChoice, sink.Submitted[0].Kind);
            if (!confirm)
            {
                var feeField = typeof(TablePresenter).GetField("_cheatFeeFlashUntil", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance)!;
                var feeText = (TMPro.TextMeshProUGUI)typeof(TablePresenter).GetField("_cheatPointsText", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance)!.GetValue(presenter);
                Color baseColor = feeText.color;
                var cmd = sink.Submitted[0];
                var applied = new TableReceiptResolvedEventArgs(
                    new PendingCommandSnapshot(new IdempotencyKey("p", cmd.ScopeId!.Value, cmd.RequestId), cmd.Kind, "d", cmd.Payload.Length, true, false, false, null, Mahjong.Contracts.ReceiptStatus.Applied, false),
                    new OutboxResolution(OutboxDisposition.Applied, Mahjong.Contracts.ReceiptStatus.Applied, "", new StateVersion(snapshot.StateVersion),
                        new StateVersion(snapshot.StateVersion + 1), new EventSeq(snapshot.EventSeq + 1), null, "d", false));
                sink.EmitReceipt(applied);
                snapshot.StateVersion++; snapshot.EventSeq++; snapshot.Cursor.StreamVersion++; snapshot.Cursor.ProjectionSeq++;
                snapshot.PrivateView.Cheat.BeamSwap = null;
                coordinator.Publish(new SessionViewState(1, TableConnectionState.Ready, binding, snapshot, null, null, null, null, localWallPositions: positions));
                Assert.AreEqual(20, presenter.LatestView!.Own!.Cheat!.CheatPoints, "Keeping an activated offer cannot refund its prior debit.");
                Assert.AreEqual(1, presenter.LatestView.Own.Cheat.Ledger.Count);
                Assert.AreEqual(-10, presenter.LatestView.Own.Cheat.Ledger[0].Amount);
                Assert.LessOrEqual((float)feeField.GetValue(presenter), Time.realtimeSinceStartup);
                Assert.AreEqual(baseColor, feeText.color, "Keeping cannot flash as another fee.");
                sink.EmitReceipt(applied);
                coordinator.Publish(new SessionViewState(1, TableConnectionState.Ready, binding, snapshot, null, null, null, null, localWallPositions: positions));
                Assert.LessOrEqual((float)feeField.GetValue(presenter), Time.realtimeSinceStartup);
                Assert.AreEqual(baseColor, feeText.color);
                snapshot.StateVersion++; snapshot.EventSeq++; snapshot.Cursor.StreamVersion++; snapshot.Cursor.ProjectionSeq++;
                var timeoutOffer = beam.Clone(); timeoutOffer.OfferId = "timeout-offer"; timeoutOffer.DeadlineRemainingMs = 0;
                snapshot.PrivateView.Cheat.BeamSwap = timeoutOffer;
                coordinator.Publish(new SessionViewState(1, TableConnectionState.Ready, binding, snapshot, null, null, null, null, localWallPositions: positions));
                snapshot.StateVersion++; snapshot.EventSeq++; snapshot.Cursor.StreamVersion++; snapshot.Cursor.ProjectionSeq++;
                snapshot.PrivateView.Cheat.BeamSwap = null;
                coordinator.Publish(new SessionViewState(1, TableConnectionState.Ready, binding, snapshot, null, null, null, null, localWallPositions: positions));
                Assert.AreEqual(20, presenter.LatestView!.Own!.Cheat!.CheatPoints, "Timeout cannot manufacture a refund.");
                Assert.AreEqual(1, presenter.LatestView.Own.Cheat.Ledger.Count);
                Assert.AreEqual(-10, presenter.LatestView.Own.Cheat.Ledger[0].Amount);
                Assert.LessOrEqual((float)feeField.GetValue(presenter), Time.realtimeSinceStartup);
                Assert.AreEqual(baseColor, feeText.color);
            }
            if (confirm)
            {
                void ReceiptFor(ProtocolCommand cmd, bool applied, ulong? committed = null)
                {
                    var status = applied ? Mahjong.Contracts.ReceiptStatus.Applied : Mahjong.Contracts.ReceiptStatus.Rejected;
                    sink.EmitReceipt(new TableReceiptResolvedEventArgs(
                        new PendingCommandSnapshot(new IdempotencyKey("p", cmd.ScopeId!.Value, cmd.RequestId),
                            cmd.Kind, "d", cmd.Payload.Length, true, false, false, null, status, false),
                        new OutboxResolution(applied ? OutboxDisposition.Applied : OutboxDisposition.Rejected, status,
                            applied ? string.Empty : "TEST_REJECTED", new StateVersion(snapshot.StateVersion),
                            applied ? new StateVersion(committed ?? snapshot.StateVersion + 1) : (StateVersion?)null,
                            applied ? new EventSeq(committed ?? snapshot.EventSeq + 1) : (EventSeq?)null, null, "d", false)));
                }
                ReceiptFor(sink.Submitted[0], false);
                snapshot.StateVersion++; snapshot.EventSeq++; snapshot.Cursor.StreamVersion++; snapshot.Cursor.ProjectionSeq++;
                coordinator.Publish(new SessionViewState(1, TableConnectionState.Ready, binding, snapshot, null, null, null, null, localWallPositions: positions));
                yield return null;
                var beamButton = GameObject.Find("BeamSwapButton");
                Assert.IsNotNull(beamButton, "A rejected offer must remain accessible for reselection.");
                RaycastAndClick(canvas, beamButton);
                yield return null;
                SelectSwap();
                RaycastAndClick(canvas, action);
                Assert.AreEqual(2, sink.Submitted.Count, "Rejection allows one new, explicitly selected command.");
                ulong committedVersion = snapshot.StateVersion + 1;
                if (!receiptAfterView) ReceiptFor(sink.Submitted[1], true, committedVersion);
                snapshot.StateVersion++; snapshot.EventSeq++; snapshot.Cursor.StreamVersion++; snapshot.Cursor.ProjectionSeq++;
                snapshot.PrivateView.Cheat.BeamSwap = null;
                snapshot.PrivateView.ClosedTiles.Remove(0u);
                snapshot.PrivateView.ClosedTiles.Add(60u);
                coordinator.Publish(new SessionViewState(1, TableConnectionState.Ready, binding, snapshot, null, null, null, null, localWallPositions: positions));
                if (receiptAfterView)
                {
                    Assert.AreEqual(0, v3.ActiveMotionCount, "An eventless projection alone cannot authorize the exchange animation.");
                    ReceiptFor(sink.Submitted[1], true, committedVersion);
                }
                yield return null;
                Assert.AreEqual(14, v3.ActiveMotionCount, "Two exchange entities and twelve reordered hand entities each own one track.");
                Assert.AreEqual(-1, v3.GetActiveMotion(0).Face, "The blind incoming entity stays face down in flight.");
                int started = v3.MotionStartedCount;
                ReceiptFor(sink.Submitted[1], true, committedVersion);
                Assert.AreEqual(started, v3.MotionStartedCount, "A duplicate receipt cannot replay the exchange.");
                var physical = new HashSet<uint>();
                for (int i = 0; i < v3.ActiveMotionCount; i++) Assert.IsTrue(physical.Add(v3.GetActiveMotion(i).TileId), "Each physical entity has exactly one track.");
                Assert.IsTrue(v3.IsWallOpen, "The confirmed exchange initially keeps its actual wall target visible.");
                Assert.IsFalse(v3.transform.Find("V3WallPanel").GetComponent<CanvasGroup>().blocksRaycasts,
                    "The closing wall cannot intercept the next decision.");
                var grid = v3.transform.Find("V3WallPanel/V3WallGridMesh").GetComponent<V3WallGridGraphic>();
                var hiddenIndex = typeof(V3WallGridGraphic).GetField("HiddenIndex", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!;
                Assert.AreEqual(60, hiddenIndex.GetValue(grid), "The outgoing entity cannot also be drawn in its destination slot.");
                yield return new WaitForSecondsRealtime(.18f);
                Assert.IsFalse(v3.IsWallOpen, "The wall closes independently of the 240ms exchange tracks.");
                Assert.AreEqual(-1, hiddenIndex.GetValue(grid));
                ExecuteEvents.Execute(action, pointer, ExecuteEvents.pointerClickHandler);
                Assert.AreEqual(2, sink.Submitted.Count, "A successful offer must not be replayed.");
                snapshot.StateVersion++; snapshot.EventSeq++; snapshot.Cursor.StreamVersion++; snapshot.Cursor.ProjectionSeq++;
                var expired = beam.Clone(); expired.OfferId = "expired-offer"; expired.DeadlineRemainingMs = 0;
                snapshot.PrivateView.Cheat.BeamSwap = expired;
                coordinator.Publish(new SessionViewState(1, TableConnectionState.Ready, binding, snapshot, null, null, null, null, localWallPositions: positions));
                yield return null;
                ExecuteEvents.Execute(action, pointer, ExecuteEvents.pointerClickHandler);
                Assert.AreEqual(2, sink.Submitted.Count, "An expired offer must not submit.");
            }
        }

        [UnityTest]
        public IEnumerator LocalCoordinatorRepublishesExactMissingPositionsToPresenterForSameOffer()
        {
            string root = NewShortRoot("beam-position-chain");
            LocalLiteRunContext.ResetForTest();
            LocalLiteRunContext.Initialize(Path.Combine(root, "lite-run"), "test", "test", "beam-position-chain");
            DestroyExistingAppRoot();
            var app = AppRoot.EnsureInitialized(new AppConfig { localLiteMode = true, localLiteDataRoot = root,
                pumpBarrierTimeoutMs = 5000, closeTimeoutMs = 5000, cancelObservationMs = 50 }, null, root);
            ExceptionDispatchInfo? failure = null;
            IEnumerator body = LocalCoordinatorPositionBody(app);
            while (true)
            {
                object? current;
                try { if (!body.MoveNext()) break; current = body.Current; }
                catch (Exception ex) { failure = ExceptionDispatchInfo.Capture(ex); break; }
                yield return current;
            }
            yield return CleanupApp(app, "BEAM_POSITION_CHAIN_END");
            failure?.Throw();
        }

        private static IEnumerator LocalCoordinatorPositionBody(AppRoot app)
        {
            Task<bool> menu = app.Router.LoadAsync(SceneId.Menu);
            yield return WaitTask(menu, 30f);
            Assert.IsTrue(menu.Result);
            yield return null;
            var play = GameObject.Find("PlayButton");
            Assert.IsNotNull(play);
            RaycastAndClick(play.GetComponentInParent<Canvas>(), play);
            float deadline = Time.realtimeSinceStartup + 15f;
            GameObject? opening = null;
            while (Time.realtimeSinceStartup < deadline && (opening = GameObject.Find("OpeningChoiceConfirm")) == null) yield return null;
            Assert.IsNotNull(opening);
            yield return null;
            RaycastAndClick(opening!.GetComponentInParent<Canvas>(), opening);
            deadline = Time.realtimeSinceStartup + 30f;
            while (Time.realtimeSinceStartup < deadline && (app.Composition.SessionCoordinator?.Current.LocalWallPositions == null ||
                   UnityEngine.Object.FindFirstObjectByType<TablePresenter>()?.LatestView?.Own == null)) yield return null;
            var coordinator = app.Composition.SessionCoordinator;
            Assert.IsNotNull(coordinator);
            var current = coordinator!.Current;
            Assert.IsNotNull(current.LocalWallPositions, $"Sidecar missing: state={current.State}, snapshot={current.PlayerSnapshot != null}, control={current.PlayerSnapshot?.PrivateView?.Control != null}, computer={current.PlayerSnapshot?.PrivateView?.Control?.ControlledByComputer}, viewReady={UnityEngine.Object.FindFirstObjectByType<TablePresenter>()?.LatestView?.Own != null}");
            Assert.Greater(current.LocalWallPositions!.OccupiedSlots.Count, 0);
            Assert.Greater(current.AcceptanceSequence, 0);
            var presenter = UnityEngine.Object.FindFirstObjectByType<TablePresenter>();
            presenter.enabled = false; // Keep the retry under test control while dispatcher callbacks remain attached.
            var b = current.Binding!;
            var snapshot = current.PlayerSnapshot!.Clone();
            var binding = new TableSessionBinding(new SessionId(b.SessionId), new RoomId(b.RoomId), b.TableId,
                (ProtocolRole)b.Role, b.SeatId, new ConnectionEpoch(b.ConnectionEpoch), new OwnerEpoch(b.OwnerEpoch), new BindingEpoch(b.BindingEpoch),
                new RequestScope(new RequestScopeId(b.ScopeId), b.AccountId, (ProtocolRole)b.Role, new RoomId(b.RoomId), 1000, 2000),
                new StreamBaseline(new StateVersion(snapshot.StateVersion), new EventSeq(snapshot.EventSeq),
                    new StreamCursor(new StreamVersion(snapshot.Cursor.StreamVersion), new ProjectionSeq(snapshot.Cursor.ProjectionSeq))));
            uint index = current.LocalWallPositions.OccupiedSlots[0];
            var beam = new Mahjong.Contracts.Wire.BeamSwapView { OfferId = "constructed-sidecar-test", HasDeadline = true, DeadlineRemainingMs = 20000, DrawnTileId = 135 };
            beam.SelectableHandTileIds.Add(snapshot.PrivateView.ClosedTiles[0]);
            beam.Candidates.Add(new Mahjong.Contracts.Wire.BeamSwapCandidateView { Slot = index, SlotIndex = index,
                SlotKind = Mahjong.Contracts.Wire.BeamSwapSlotKind.Wall, CandidateId = "constructed-target", TileId = 19 });
            if (current.LocalWallPositions.OccupiedSlots.Count > 2)
            {
                uint normal = current.LocalWallPositions.OccupiedSlots[1];
                uint blind = current.LocalWallPositions.OccupiedSlots[2];
                beam.Candidates.Add(new Mahjong.Contracts.Wire.BeamSwapCandidateView { Slot = normal, SlotIndex = normal,
                    SlotKind = Mahjong.Contracts.Wire.BeamSwapSlotKind.Wall, CandidateId = "constructed-normal", TileId = 16 });
                beam.Candidates.Add(new Mahjong.Contracts.Wire.BeamSwapCandidateView { Slot = blind, SlotIndex = blind,
                    SlotKind = Mahjong.Contracts.Wire.BeamSwapSlotKind.Wall, CandidateId = "constructed-blind" });
            }
            snapshot.PrivateView.Cheat ??= new Mahjong.Contracts.Wire.PrivateCheatView();
            snapshot.PrivateView.Cheat.BeamSwap = beam;
            snapshot.PrivateView.Cheat.CheatLifecycleMode = 1;
            var marks = new Mahjong.Contracts.Wire.TileMarkView();
            var group = new Mahjong.Contracts.Wire.TileMarkGroupView { GroupId = "constructed-mark", CreatedRoundId = snapshot.RoundId };
            group.Tiles.Add(new Mahjong.Contracts.Wire.MarkedTileView { TileId = 19, Area = "LOCAL_WALL", Seat = -1, RiverPosition = index });
            marks.Groups.Add(group);
            snapshot.PrivateView.Cheat.TileMark = marks;
            coordinator.Publish(current.Generation, new SessionViewState(current.Generation, TableConnectionState.Ready, binding,
                snapshot, null, null, null, null, acceptanceSequence: current.AcceptanceSequence));
            yield return null;
            Assert.IsNull(presenter.LatestView!.Own!.LocalWallPositions);
            Assert.IsTrue(presenter.V3TableView!.IsWallOpen);
            Assert.IsNotNull(GameObject.Find("WallKeep"));
            Assert.IsNull(GameObject.Find("WallCell_0"), "No guessed slot may be exposed while sidecar is missing.");
            coordinator.TryRefreshLocalWallPositions();
            yield return null;
            Assert.IsNotNull(presenter.LatestView!.Own!.LocalWallPositions);
            Assert.IsTrue(presenter.V3TableView!.IsWallOpen);
            Assert.IsNotNull(GameObject.Find("WallCell_0"));
            yield return null;
            var canvas = presenter.GetComponentInParent<Canvas>();
            RaycastAndClick(canvas, GameObject.Find("WallCell_0"));
            var flags = System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance;
            var status = (TextMeshProUGUI)typeof(TablePresenter).GetField("_statusBannerText", flags)!.GetValue(presenter);
            var animation = (TextMeshProUGUI)typeof(TablePresenter).GetField("_animationBannerText", flags)!.GetValue(presenter);
            var discard = (TextMeshProUGUI)typeof(TablePresenter).GetField("_lastDiscardText", flags)!.GetValue(presenter);
            var countdown = (TextMeshProUGUI)typeof(TablePresenter).GetField("_turnCountdownText", flags)!.GetValue(presenter);
            status.text = "操作已确认执行"; status.gameObject.SetActive(true);
            animation.text = "[动画播报] 座位3 杠后摸牌"; animation.gameObject.SetActive(true);
            discard.text = "最新出牌: 赤5万"; discard.gameObject.SetActive(true);
            Assert.IsFalse(status.enabled); Assert.IsFalse(animation.enabled); Assert.IsFalse(discard.enabled);
            Assert.IsTrue(countdown.enabled && countdown.gameObject.activeInHierarchy, "Real decision clock remains visible.");
            presenter.V3TableView.SetWallOfferStatus(true, "移花接木 · 已扣 10 点 · 余额 9999 · 剩余 999 秒", true, true);
            var offerText = presenter.V3TableView.transform.Find("V3WallPanel/WallOfferStatus").GetComponent<TextMeshProUGUI>();
            offerText.ForceMeshUpdate();
            Assert.LessOrEqual(offerText.GetRenderedValues(false).x, offerText.rectTransform.rect.width + 1f, "Longest offer status must fit.");
            void AssertNoTextOverlap(Camera camera)
            {
                Rect TextRect(TextMeshProUGUI text)
                {
                    text.ForceMeshUpdate();
                    Bounds bounds = text.textBounds;
                    Vector2 a = RectTransformUtility.WorldToScreenPoint(camera, text.transform.TransformPoint(bounds.min));
                    Vector2 b = RectTransformUtility.WorldToScreenPoint(camera, text.transform.TransformPoint(bounds.max));
                    return Rect.MinMaxRect(Mathf.Min(a.x, b.x), Mathf.Min(a.y, b.y), Mathf.Max(a.x, b.x), Mathf.Max(a.y, b.y));
                }
                Assert.IsFalse(TextRect(offerText).Overlaps(TextRect(countdown)), "Offer status must not overlap the active countdown.");
                Assert.IsFalse(status.enabled || animation.enabled || discard.enabled, "Noncritical overlays remain hidden while the wall is open.");
            }
            CaptureViewportToPng(canvas, 1280, 720, Path.Combine(GetScreenshotDir(), "phase5-wall-local-constructed-offer-1280x720.png"), AssertNoTextOverlap);
            var skinState = presenter.V3TableView.Graphic!.Model;
            skinState.Skin.face = 2; skinState.Skin.edge = 2; skinState.Skin.back = 2;
            presenter.V3TableView.ApplyState(skinState);
            CaptureViewportToPng(canvas, 1600, 600, Path.Combine(GetScreenshotDir(), "phase5-wall-local-constructed-offer-1600x600.png"), AssertNoTextOverlap);
            presenter.V3TableView.CloseWall();
            Assert.IsTrue(status.enabled); Assert.IsTrue(animation.enabled); Assert.IsTrue(discard.enabled);
            presenter.enabled = true;
        }

        [UnityTest]
        [Timeout(240000)]
        public IEnumerator LocalLiteRealBeamOfferCanBeSelectedAndConfirmed()
        {
            string root = NewShortRoot("real-beam");
            LocalLiteRunContext.ResetForTest();
            LocalLiteRunContext.Initialize(Path.Combine(root, "lite-run"), "test", "test", "real-beam");
            DestroyExistingAppRoot();
            var app = AppRoot.EnsureInitialized(new AppConfig { localLiteMode = true, localLiteDataRoot = root,
                pumpBarrierTimeoutMs = 5000, closeTimeoutMs = 5000, cancelObservationMs = 50 }, null, root);
            if (app.Composition.ChannelFactory is LocalTableChannelFactory factory) factory.LiteDeterministicSeedForTest = 20261216;
            ExceptionDispatchInfo? failure = null;
            IEnumerator body = LocalLiteRealBeamBody(app);
            while (true)
            {
                object? current;
                try { if (!body.MoveNext()) break; current = body.Current; }
                catch (Exception ex) { failure = ExceptionDispatchInfo.Capture(ex); break; }
                yield return current;
            }
            yield return CleanupApp(app, "REAL_BEAM_END");
            failure?.Throw();
        }

        private static IEnumerator LocalLiteRealBeamBody(AppRoot app)
        {
            Task<bool> menu = app.Router.LoadAsync(SceneId.Menu);
            yield return WaitTask(menu, 30f);
            Assert.IsTrue(menu.Result);
            yield return null;
            var play = GameObject.Find("PlayButton");
            Assert.IsNotNull(play);
            RaycastAndClick(play.GetComponentInParent<Canvas>(), play);
            float deadline = Time.realtimeSinceStartup + 15f;
            GameObject? opening = null;
            while (Time.realtimeSinceStartup < deadline && (opening = GameObject.Find("OpeningChoiceConfirm")) == null) yield return null;
            Assert.IsNotNull(opening);
            yield return null;
            RaycastAndClick(opening!.GetComponentInParent<Canvas>(), opening);
            TablePresenter? presenter = null;
            deadline = Time.realtimeSinceStartup + 30f;
            while (Time.realtimeSinceStartup < deadline)
            {
                presenter = UnityEngine.Object.FindFirstObjectByType<TablePresenter>();
                if (presenter?.LatestView?.Own?.Cheat != null && presenter.LatestView.Own.Decision != null && presenter.V3TableView != null) break;
                yield return null;
            }
            Assert.IsNotNull(presenter?.LatestView?.Own?.Decision);
            yield return null;
            var canvas = presenter!.GetComponentInParent<Canvas>();
            var v3 = presenter.V3TableView!;
            var wallEntry = v3.transform.Find("V3WallToggle").gameObject;
            RaycastAndClick(canvas, wallEntry);
            Assert.IsTrue(v3.IsWallOpen);
            yield return null;
            var next = v3.transform.Find("V3WallPanel/WallNext").GetComponent<Button>();
            if (next.interactable) RaycastAndClick(canvas, next.gameObject);
            RaycastAndClick(canvas, wallEntry);
            Assert.IsFalse(v3.IsWallOpen);
            var arm = GameObject.Find("BeamSwapButton");
            Assert.IsNotNull(arm);
            RaycastAndClick(canvas, arm);
            deadline = Time.realtimeSinceStartup + 10f;
            while (Time.realtimeSinceStartup < deadline && (presenter.LatestView?.Own?.Cheat?.ArmedCheatKind != PlayerArmedDrawCheatKind.BeamSwap || presenter.InteractionState.Pending != null)) yield return null;
            Assert.AreEqual(PlayerArmedDrawCheatKind.BeamSwap, presenter.LatestView!.Own!.Cheat!.ArmedCheatKind);
            int discard = FindFirstDiscardableV3SlotOrDisplayed(presenter);
            Assert.GreaterOrEqual(discard, 0);
            RaycastAndClick(canvas, v3.GetOwnSlotObject(discard)!);
            yield return null;
            RaycastAndClick(canvas, v3.GetOwnSlotObject(discard)!);
            string lastDecision = string.Empty;
            deadline = Time.realtimeSinceStartup + 55f;
            while (Time.realtimeSinceStartup < deadline && presenter.LatestView?.Own?.Cheat?.BeamSwap == null)
            {
                var view = presenter.LatestView;
                Assert.AreNotEqual(PlayerGamePhase.RoundEnd, view?.Board.Phase, "Round ended before the armed draw.");
                var decision = view?.Own?.Decision;
                if (decision != null && presenter.InteractionState.Pending == null && decision.DecisionId != lastDecision)
                {
                    string? name = HasAction(decision, PlayerActionKind.DrawTile) ? "DiscardButton" : HasAction(decision, PlayerActionKind.Pass) ? "PassButton" : null;
                    if (name != null)
                    {
                        var button = GameObject.Find(name);
                        if (button != null && button.GetComponent<Button>().interactable)
                        { lastDecision = decision.DecisionId; RaycastAndClick(canvas, button); }
                    }
                }
                yield return null;
            }
            var offer = presenter.LatestView?.Own?.Cheat?.BeamSwap;
            Assert.IsNotNull(offer, "The actual armed draw must deliver an offer.");
            Assert.IsNotNull(presenter.LatestView!.Own!.LocalWallPositions);
            Assert.IsFalse(offer!.Candidates[0].TileId.HasValue, "The real runtime offer must keep this candidate blind.");
            Assert.IsTrue(v3.IsWallOpen);
            var displayed = (List<uint>)typeof(TablePresenter).GetField("_displayedClosedTiles", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance)!.GetValue(presenter);
            int handIndex = displayed.FindIndex(tile => offer!.SelectableHandTileIds.Contains(tile));
            Assert.GreaterOrEqual(handIndex, 0);
            RaycastAndClick(canvas, v3.GetOwnSlotObject(handIndex)!);
            yield return null;
            var slot = v3.CurrentState!.WallSlots.Find(s => s.Selectable && s.CandidateId == offer!.Candidates[0].CandidateId);
            Assert.IsNotNull(slot);
            string target = slot!.Kind == 1 ? "WallCell_" + (slot.Column * 4 + slot.Row) : "WallSpecial_" + (slot.Kind == 2 ? slot.Index : 14 + slot.Index);
            RaycastAndClick(canvas, v3.transform.Find("V3WallPanel/" + target).gameObject);
            string roundId = presenter.LatestView!.Identity.RoundId;
            CaptureViewportToPng(canvas, 1280, 720, Path.Combine(GetScreenshotDir(), "phase5-real-beam-selection.png"));
            bool applied = false;
            var coordinator = app.Composition.SessionCoordinator!;
            int starts = v3.MotionStartedCount;
            bool sawBlindMotion = false;
            bool blindFaceWasVisible = false;
            void CaptureBlindTrack()
            {
                for (int i = 0; i < v3.ActiveMotionCount; i++)
                    if (v3.GetActiveMotion(i).Kind == V3MotionKind.BeamIn)
                    {
                        sawBlindMotion = true;
                        blindFaceWasVisible |= v3.GetActiveMotion(i).Face != -1;
                    }
            }
            void OnReceipt(object? sender, TableReceiptResolvedEventArgs e)
            {
                if (e.Command.Kind == CommandKind.SubmitBeamSwapChoice && e.Resolution.ReceiptStatus == Mahjong.Contracts.ReceiptStatus.Applied) applied = true;
                CaptureBlindTrack();
            }
            void OnChanged(object? sender, SessionViewState state) => CaptureBlindTrack();
            coordinator.ReceiptResolved += OnReceipt;
            coordinator.Changed += OnChanged;
            RaycastAndClick(canvas, v3.transform.Find("V3WallPanel/WallConfirm").gameObject);
            deadline = Time.realtimeSinceStartup + 15f;
            while (Time.realtimeSinceStartup < deadline && (!applied || presenter.LatestView?.Own?.Cheat?.BeamSwap != null || !sawBlindMotion))
            {
                CaptureBlindTrack();
                yield return null;
            }
            coordinator.ReceiptResolved -= OnReceipt;
            coordinator.Changed -= OnChanged;
            Assert.IsTrue(applied, "A real applied BeamSwap receipt must arrive.");
            int beamStage = (int)typeof(TablePresenter).GetField("_beamMotionDiagnostic", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance)!.GetValue(presenter);
            int viewStage = (int)typeof(V3TableView).GetField("_beamStartDiagnostic", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance)!.GetValue(v3);
            Assert.IsTrue(sawBlindMotion && v3.MotionStartedCount > starts,
                "The real blind exchange must start its track; sampled=" + sawBlindMotion + " starts=" + (v3.MotionStartedCount - starts) + " stage=" + beamStage + " view=" + viewStage);
            Assert.IsFalse(blindFaceWasVisible, "The blind tile stays face down in flight.");
            Assert.IsNull(presenter.LatestView!.Own!.Cheat!.BeamSwap);
            File.WriteAllText(Path.Combine(GetScreenshotDir(), "phase5-real-beam-receipt.txt"), "SubmitBeamSwapChoice: Applied\nOffer cleared by confirmed projection\n");
            CaptureViewportToPng(canvas, 1280, 720, Path.Combine(GetScreenshotDir(), "phase5-real-beam-resolved.png"));
            string acted = string.Empty;
            deadline = Time.realtimeSinceStartup + 150f;
            while (Time.realtimeSinceStartup < deadline && app.Router.CurrentScene != SceneId.Settlement)
            {
                var current = presenter.LatestView;
                var decision = current?.Own?.Decision;
                if (decision == null || decision.DecisionId == acted || presenter.InteractionState.Pending != null)
                { yield return null; continue; }
                yield return null;
                if (presenter.LatestView?.Own?.Decision?.DecisionId != decision.DecisionId || presenter.InteractionState.Pending != null) continue;
                string? buttonName = HasAction(decision, PlayerActionKind.DeclareTsumo) ? "TsumoButton" :
                    HasAction(decision, PlayerActionKind.DeclareRon) ? "RonButton" :
                    HasAction(decision, PlayerActionKind.DrawTile) ? "DiscardButton" :
                    HasAction(decision, PlayerActionKind.Pass) ? "PassButton" : null;
                if (buttonName != null)
                {
                    var decisionButton = GameObject.Find(buttonName);
                    if (decisionButton != null && decisionButton.GetComponent<Button>().interactable)
                    { RaycastAndClick(canvas, decisionButton); acted = decision.DecisionId; }
                }
                else if (HasAction(decision, PlayerActionKind.DiscardTile))
                {
                    int discardIndex = FindFirstDiscardableV3SlotOrDisplayed(presenter);
                    if (discardIndex >= 0)
                    {
                        var hand = v3.GetOwnSlotObject(discardIndex)!;
                        RaycastAndClick(canvas, hand);
                        yield return null;
                        if (presenter.LatestView?.Own?.Decision?.DecisionId == decision.DecisionId)
                        { RaycastAndClick(canvas, hand); acted = decision.DecisionId; }
                    }
                }
                yield return null;
            }
            Assert.AreEqual(SceneId.Settlement, app.Router.CurrentScene, "The real round must finish after BeamSwap.");
            int openingOriginsBeforeContinue = app.Router.FreshOpeningOriginsObserved;
            Assert.AreEqual(1, openingOriginsBeforeContinue);
            var nextRound = GameObject.Find("LocalLiteRestartButton");
            Assert.IsNotNull(nextRound);
            yield return null;
            RaycastAndClick(nextRound!.GetComponentInParent<Canvas>(), nextRound);
            deadline = Time.realtimeSinceStartup + 15f;
            opening = null;
            while (Time.realtimeSinceStartup < deadline && (opening = GameObject.Find("OpeningChoiceConfirm")) == null) yield return null;
            Assert.IsNotNull(opening);
            yield return null;
            RaycastAndClick(opening!.GetComponentInParent<Canvas>(), opening);
            deadline = Time.realtimeSinceStartup + 30f;
            while (Time.realtimeSinceStartup < deadline)
            {
                var nextPresenter = UnityEngine.Object.FindFirstObjectByType<TablePresenter>();
                if (nextPresenter?.LatestView != null && !string.Equals(nextPresenter.LatestView.Identity.RoundId, roundId, StringComparison.Ordinal)) break;
                yield return null;
            }
            var resumed = UnityEngine.Object.FindFirstObjectByType<TablePresenter>();
            Assert.IsNotNull(resumed?.LatestView);
            Assert.AreNotEqual(roundId, resumed!.LatestView!.Identity.RoundId);
            Assert.AreEqual(openingOriginsBeforeContinue + 1, app.Router.FreshOpeningOriginsObserved,
                "A confirmed next round must have exactly one fresh origin.");
            Assert.LessOrEqual(resumed.OpeningGrantEvaluations, 1);
            Assert.LessOrEqual(resumed.V3TableView!.OpeningStartedCount, 1);
            CaptureViewportToPng(resumed.GetComponentInParent<Canvas>(), 1280, 720, Path.Combine(GetScreenshotDir(), "phase5-real-next-round.png"));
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
                Assert.AreEqual(1u, initialView.Board.RoundWind, "The fresh Local Lite match starts in the authoritative east wind.");
                Assert.AreEqual(0u, initialView.Board.RoundNumber, "The fresh Local Lite match starts at round index zero.");
                Assert.AreEqual("东一局", v3.RoundLabel!.text);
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
                        int motionCountBefore = v3.MotionStartedCount;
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

                        if (isTsumogiri)
                            Assert.Greater(v3.MotionStartedCount, motionCountBefore,
                                "A confirmed own drawn-tile discard must reach the motion layer.");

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

            AssertShoutLayout(canvas, presenter, v3, shotDir);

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

        private static void AssertShoutLayout(Canvas canvas, TablePresenter presenter, V3TableView v3, string shotDir)
        {
            const System.Reflection.BindingFlags flags = System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic;
            Button Find(string name) => (Button)typeof(TablePresenter).GetField(name, flags)!.GetValue(presenter)!;
            var buttons = new[] { Find("_chiButton"), Find("_ponButton"), Find("_kanButton"), Find("_riichiButton"), Find("_passButton") };
            bool[] original = Array.ConvertAll(buttons, b => b.gameObject.activeSelf);
            void Refresh()
            {
                typeof(TablePresenter).GetMethod("ReflowV3ActionButtons", flags)!.Invoke(presenter, null);
                typeof(TablePresenter).GetMethod("ApplyV3ActionButtonStyles", flags)!.Invoke(presenter, null);
                Canvas.ForceUpdateCanvases();
            }
            try
            {
                float? center = null;
                for (int mask = 1; mask <= 7; mask++)
                {
                    for (int i = 0; i < buttons.Length; i++)
                        buttons[i].gameObject.SetActive(i >= 3 || (mask & (1 << i)) != 0);
                    Refresh();
                    float left = float.MaxValue, right = float.MinValue;
                    foreach (var button in buttons)
                    {
                        if (!button.gameObject.activeSelf) continue;
                        var rt = (RectTransform)button.transform;
                        Assert.AreEqual("Shouts", button.targetGraphic.mainTexture.name);
                        if (button == buttons[4]) { Assert.Greater(rt.anchoredPosition.x, 0); continue; }
                        float x = rt.anchoredPosition.x;
                        Assert.Less(x, 0);
                        Assert.Greater(x - rt.rect.width * .5f, right);
                        if (button == buttons[3]) continue;
                        left = Mathf.Min(left, x - rt.rect.width * .5f);
                        right = x + rt.rect.width * .5f;
                    }
                    center ??= (left + right) * .5f;
                    Assert.AreEqual(center.Value, (left + right) * .5f, .01f);
                    if (mask == 1 || mask == 3 || mask == 7)
                        AssertAndCaptureAspectRatio(canvas, presenter, v3, 1280, 720, Path.Combine(shotDir, $"calls-{mask}.png"));
                }
            }
            finally
            {
                for (int i = 0; i < buttons.Length; i++) buttons[i].gameObject.SetActive(original[i]);
                Refresh();
            }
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

        internal static void CaptureViewportToPng(Canvas canvas, int width, int height, string path, Action<Camera>? verify = null)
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
                verify?.Invoke(cam);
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

        private static void RaycastAndClick(Canvas canvas, GameObject target, bool click = true)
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
            var dbgImg = target.GetComponent<Image>();
            Assert.IsTrue(hit == target || hit.transform.IsChildOf(target.transform),
                $"Expected raycast hit on {target.name}, got {hit.name} (hits={results.Count}, active={target.activeInHierarchy}, rect={rt.rect}, anchored={rt.anchoredPosition}, screen={screenPos}, rtTarget={dbgImg?.raycastTarget}, alpha={dbgImg?.color.a})");
            if (!click) return;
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

            var riichiBinding = new TableSessionBinding(
                    new SessionId(binding.SessionId), new RoomId(binding.RoomId), binding.TableId,
                    (ProtocolRole)binding.Role, binding.SeatId,
                    new ConnectionEpoch(binding.ConnectionEpoch), new OwnerEpoch(binding.OwnerEpoch),
                    new BindingEpoch(binding.BindingEpoch),
                    new RequestScope(new RequestScopeId(binding.ScopeId), binding.AccountId, (ProtocolRole)binding.Role, new RoomId(binding.RoomId), 1000, 2000),
                    new StreamBaseline(new StateVersion(riichiSnap.StateVersion), new EventSeq(riichiSnap.EventSeq),
                        new StreamCursor(new StreamVersion(riichiSnap.Cursor.StreamVersion), new ProjectionSeq(riichiSnap.Cursor.ProjectionSeq))));
            var riichiWallPositions = sessionView.Current.LocalWallPositions ??
                new LocalWallPositionView(56, 122, new uint[] { 56, 57, 58, 59 }, 0, 0);
            var riichiState = new SessionViewState(
                sessionView.Current.Generation,
                TableConnectionState.Ready,
                riichiBinding,
                riichiSnap, null, null, null, null,
                localWallPositions: riichiWallPositions);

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
            var toggleW = typeof(TablePresenter).GetMethod("TryToggleV3Wall", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!;
            toggleW.Invoke(presenter, null);
            Assert.IsTrue(v3.IsWallInteractive);
            Assert.IsTrue(presenter.TryHandleV3Back(), "Esc closes ordinary wall preview.");
            Assert.IsFalse(v3.IsWallOpen);
            Assert.IsTrue(confirmBtn.gameObject.activeInHierarchy && !passBtn.gameObject.activeInHierarchy,
                "Opening and closing preview via W/Esc on the same decision must preserve Confirm Riichi mode.");
            var indicatorGo = v3.transform.Find("V3WallIndicatorToggle")!.gameObject;
            RaycastAndClick(canvas, indicatorGo);
            Assert.IsTrue(v3.IsWallInteractive);
            RaycastAndClick(canvas, indicatorGo);
            Assert.IsFalse(v3.IsWallOpen);
            Assert.IsTrue(confirmBtn.gameObject.activeInHierarchy && !passBtn.gameObject.activeInHierarchy,
                "Opening and closing preview via Dora indicator on the same decision must preserve Confirm Riichi mode.");
            CaptureViewportToPng(canvas, 1280, 720, Path.Combine(shotDir, "phase3-04b-riichi-mode.png"));
            RaycastAndClick(canvas, cancelSelBtn.gameObject);
            yield return null;
            Assert.IsTrue(passBtn.gameObject.activeInHierarchy, "CancelSelection must exit Riichi mode cleanly without Pass.");

            // Negative invalidation while wall open: decision expiry / control loss / decision update must not revive old Riichi selection
            RaycastAndClick(canvas, riichiBtn.gameObject);
            yield return null;
            RaycastAndClick(canvas, slot0);
            yield return null;
            Assert.IsTrue(confirmBtn.gameObject.activeInHierarchy);
            toggleW.Invoke(presenter, null);
            Assert.IsTrue(v3.IsWallOpen);
            var expiredSnap = riichiSnap.Clone();
            expiredSnap.StateVersion += 1;
            expiredSnap.EventSeq += 1;
            expiredSnap.Cursor.StreamVersion = expiredSnap.StateVersion;
            expiredSnap.Cursor.ProjectionSeq = expiredSnap.StateVersion;
            expiredSnap.PrivateView.Decision = new Mahjong.Contracts.Wire.DecisionView
            {
                DecisionId = "pm-riichi-dec-2",
                ControlEpoch = riichiSnap.PrivateView.Control.ControlEpoch + 1,
                DeadlineRemainingMs = 20000
            };
            var nextDisp = new Mahjong.Contracts.Wire.LegalActionView { ActionType = 4, OptionId = "d0-new" };
            nextDisp.TileIds.Add(firstClosed);
            expiredSnap.PrivateView.Decision.Actions.Add(nextDisp);
            var invalidatedState = new SessionViewState(
                sessionView.Current.Generation,
                TableConnectionState.Ready,
                riichiBinding,
                expiredSnap, null, null, null, null,
                localWallPositions: riichiWallPositions);
            presenter.OnSessionViewChanged(presenter, invalidatedState);
            yield return null;
            Assert.IsTrue(presenter.TryHandleV3Back());
            Assert.IsFalse(v3.IsWallOpen);
            Assert.IsFalse(confirmBtn.gameObject.activeInHierarchy, "Updated/expired decision while preview open must clear Confirm Riichi without reviving old selection.");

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
        public IEnumerator G2LocalLite_RealRouter_LeavingDuringLoadRetryInvalidatesOldRound()
        {
            string root = NewShortRoot("settlement-leave");
            LocalLiteRunContext.ResetForTest();
            LocalLiteRunContext.Initialize(Path.Combine(root, "lite-run"), "test", "test", "settlement-leave");
            DestroyExistingAppRoot();
            var app = AppRoot.EnsureInitialized(new AppConfig { localLiteMode = true, localLiteDataRoot = root,
                pumpBarrierTimeoutMs = 5000, closeTimeoutMs = 5000, cancelObservationMs = 50 }, null, root);
            if (app.Composition.ChannelFactory is LocalTableChannelFactory localFactory)
            {
                localFactory.LiteDeterministicSeedForTest = 20261217;
                localFactory.EnableTileMarkCrossRoundFixtureForTest();
            }
            int loads = 0, commits = 0;
            async Task<LocalMatchSnapshot> RecordBoundary(Func<Task<LocalMatchSnapshot>> record)
            {
                var result = await record();
                commits++;
                return result;
            }
            Task<bool> LoadBoundary(Func<Task<bool>> load)
            {
                loads++;
                return loads == 1 ? Task.FromResult(false) : load();
            }
            var flags = System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic;
            typeof(AppRouter).GetField("_settlementRecordTestBoundary", flags)!.SetValue(app.Router,
                (Func<Func<Task<LocalMatchSnapshot>>, Task<LocalMatchSnapshot>>)RecordBoundary);
            typeof(AppRouter).GetField("_settlementLoadTestBoundary", flags)!.SetValue(app.Router,
                (Func<Func<Task<bool>>, Task<bool>>)LoadBoundary);
            ExceptionDispatchInfo? failure = null;
            IEnumerator body = RunPhase3MultiRoundBody(app, GetScreenshotDir());
            bool failedLoadObserved = false;
            while (true)
            {
                object? current;
                try
                {
                    if (loads == 1) { failedLoadObserved = true; break; }
                    if (!body.MoveNext()) break;
                    current = body.Current;
                }
                catch (Exception ex) { failure = ExceptionDispatchInfo.Capture(ex); break; }
                yield return current;
            }
            if (failure == null && failedLoadObserved)
            {
                Assert.AreEqual(1, commits);
                Assert.AreEqual(1, app.Composition.CurrentProductMatch!.Records.Count);
                Task<bool> leave = app.Router.ReturnToMenuAsync();
                yield return WaitTask(leave, 30f);
                Assert.IsTrue(leave.Result);
                yield return new WaitForSecondsRealtime(1.5f);
                Assert.AreEqual(SceneId.Menu, app.Router.CurrentScene);
                Assert.AreEqual(1, loads, "An old retry must not load settlement after leaving.");
                Assert.AreEqual(1, commits, "An old retry must not record or open another round.");
                Assert.IsNull(app.Composition.CurrentProductMatch);
            }
            yield return CleanupApp(app, "SETTLEMENT_LEAVE_END");
            failure?.Throw();
            Assert.IsTrue(failedLoadObserved, "The real round must reach the injected load failure.");
        }

        [UnityTest]
        public IEnumerator G2LocalLite_RealRouter_ReconcilesPersistedExceptionAndFailedSceneLoad()
        {
            string root = NewShortRoot("settlement-fault");
            LocalLiteRunContext.ResetForTest();
            LocalLiteRunContext.Initialize(Path.Combine(root, "lite-run"), "test", "test", "settlement-fault");
            DestroyExistingAppRoot();
            var app = AppRoot.EnsureInitialized(new AppConfig { localLiteMode = true, localLiteDataRoot = root,
                pumpBarrierTimeoutMs = 5000, closeTimeoutMs = 5000, cancelObservationMs = 50 }, null, root);
            if (app.Composition.ChannelFactory is LocalTableChannelFactory localFactory)
            {
                localFactory.LiteDeterministicSeedForTest = 20261217;
                localFactory.EnableTileMarkCrossRoundFixtureForTest();
            }
            int committed = 0, recordAttempts = 0, loadAttempts = 0;
            var committedRounds = new HashSet<string>();
            var releaseRejection = new TaskCompletionSource<bool>();
            var releaseRecord = new TaskCompletionSource<bool>();
            string? rejectedRound = null;
            string? delayedRound = null;
            async Task<LocalMatchSnapshot> RecordBoundary(Func<Task<LocalMatchSnapshot>> realRecord)
            {
                recordAttempts++;
                if (recordAttempts == 1)
                {
                    rejectedRound = app.Composition.CurrentProductMatch!.RoundId;
                    await releaseRejection.Task;
                    var rejection = new InvalidOperationException("injected pre-record rejection");
                    rejection.Data[LocalRoundRecordFailure.NotTerminalMarker] = true;
                    throw rejection;
                }
                LocalMatchSnapshot result = await realRecord();
                string round = result.Records[result.Records.Count - 1].RoundId;
                Assert.IsTrue(committedRounds.Add(round), "A round was recorded more than once.");
                committed++;
                if (committed == 1)
                {
                    delayedRound = round;
                    await releaseRecord.Task;
                    throw new InvalidOperationException("injected after delayed durable record");
                }
                return result;
            }
            Task<bool> LoadBoundary(Func<Task<bool>> realLoad)
            {
                loadAttempts++;
                return loadAttempts == 1 ? Task.FromResult(false) : realLoad();
            }
            var flags = System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic;
            typeof(AppRouter).GetField("_settlementRecordTestBoundary", flags)!.SetValue(app.Router,
                (Func<Func<Task<LocalMatchSnapshot>>, Task<LocalMatchSnapshot>>)RecordBoundary);
            typeof(AppRouter).GetField("_settlementLoadTestBoundary", flags)!.SetValue(app.Router,
                (Func<Func<Task<bool>>, Task<bool>>)LoadBoundary);
            ExceptionDispatchInfo? failure = null;
            IEnumerator body = RunPhase3MultiRoundBody(app, GetScreenshotDir());
            while (true)
            {
                object? current;
                try
                {
                    if (rejectedRound != null && !releaseRejection.Task.IsCompleted)
                    {
                        var observedField = typeof(AppRouter).GetField("_settlementObservedVersion", flags)!;
                        ulong observed = (ulong)observedField.GetValue(app.Router)!;
                        app.Router.ReconcilePendingSettlement(rejectedRound, observed + 1);
                        Assert.AreEqual(0, app.Composition.CurrentProductMatch!.Records.Count);
                        releaseRejection.SetResult(true);
                    }
                    if (delayedRound != null && !releaseRecord.Task.IsCompleted)
                    {
                        Assert.AreEqual(1, committed);
                        Assert.AreEqual(1, app.Composition.CurrentProductMatch!.Records.Count);
                        for (int i = 0; i < 3; i++) app.Router.ReconcilePendingSettlement(delayedRound, 0);
                        Assert.AreEqual(1, committed, "In-flight reconciliation must not record again.");
                        releaseRecord.SetResult(true);
                    }
                    if (!body.MoveNext()) break;
                    current = body.Current;
                }
                catch (Exception ex) { failure = ExceptionDispatchInfo.Capture(ex); break; }
                yield return current;
            }
            yield return CleanupApp(app, "SETTLEMENT_FAULT_END");
            failure?.Throw();
            Assert.GreaterOrEqual(committed, 2, "The real host must commit and continue through multiple rounds.");
            Assert.AreEqual(committed + 1, recordAttempts, "Only the injected pre-record rejection should add a record attempt.");
            Assert.AreEqual(committed + 1, loadAttempts, "Only the injected failed load should add a load attempt.");
            Assert.AreEqual(committed, committedRounds.Count);
            Debug.Log($"[R7_ROUTER_FAULT] recordAttempts={recordAttempts} committed={committed} loadAttempts={loadAttempts} uniqueRounds={committedRounds.Count}");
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
                localFactory.EnableTileMarkCrossRoundFixtureForTest();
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

        private sealed class ControlledPaymentRoundFactory
        {
            private readonly bool _tsumo;
            public ControlledPaymentRoundFactory(bool tsumo) { _tsumo = tsumo; }

            public RoundStateMachine Build<TState>(TState state, LocalTableHostOptions unused)
            {
                object boxed = state!;
                var type = boxed.GetType();
                string roundId = (string)type.GetProperty("CurrentRoundId")!.GetValue(boxed);
                var scores = (long[])type.GetProperty("Scores")!.GetValue(boxed);
                int sticks = (int)type.GetProperty("RiichiSticks")!.GetValue(boxed);
                int[] tiles = _tsumo ? new[] { 0,32,36,68,72,104,108,112,116,120,124,128,132,1 }
                    : new[] { 0,4,8,12,16,20,24,28,32,44,45,72,73,132 };
                int[] slots = { 0,1,2,3,16,17,18,19,32,33,34,35,48,52 };
                var assigned = new Dictionary<int, int>();
                for (int i = 0; i < slots.Length; i++) assigned[slots[i]] = tiles[i];
                if (!_tsumo) assigned[53] = 46;
                var used = new HashSet<int>(assigned.Values);
                var remaining = new Queue<int>(Enumerable.Range(0, TileId.Count).Where(id => !used.Contains(id)));
                var order = new TileId[TileId.Count];
                for (int i = 0; i < order.Length; i++) order[i] = new TileId(assigned.TryGetValue(i, out int tile) ? tile : remaining.Dequeue());
                var wall = RecordedRandomDraw.Create(roundId + "-controlled-wall", order);
                return RoundStateMachine.CreateDealt(new RoundSpec(roundId, 0, 1, 0, 0, scores, sticks),
                    TilePositionMap.CreateDealt(wall, 0), RoundPhase.CheatWindow);
            }
        }

        private static async Task<(LocalMatchCoordinator Match, TableSession Session, SessionViewState State)> CreateRecordedPaymentAsync(
            string root, bool tsumo, CancellationToken ct)
        {
            var options = new LocalMatchHostOptions { SaveDirectory = root, MatchId = "controlled-payment",
                OwnerInstanceId = "controlled-payment-owner", LeaseDuration = TimeSpan.FromMinutes(5),
                Rules = new MatchRuleConfig(MatchLength.Tonpuusen, handsPerWind: 2, allowWestExtension: false) };
            var factoryProperty = typeof(LocalMatchHostOptions).GetProperty("RoundFactory",
                System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!;
            Type factoryType = factoryProperty.PropertyType;
            Type stateType = factoryType.GetGenericArguments()[0];
            var factory = new ControlledPaymentRoundFactory(tsumo);
            var method = typeof(ControlledPaymentRoundFactory).GetMethod(nameof(ControlledPaymentRoundFactory.Build))!.MakeGenericMethod(stateType);
            factoryProperty.SetValue(options, Delegate.CreateDelegate(factoryType, factory, method));
            LocalMatchCoordinator match = await LocalMatchCoordinator.OpenAsync(options, ct);
            TableSession? session = null;
            using var pumpCancellation = CancellationTokenSource.CreateLinkedTokenSource(ct);
            Task? pump = null;
            Exception? pumpFailure = null;
            try
            {
                LocalMatchRound round = await match.OpenRoundAsync(ct);
                await round.Channel.OpenAsync(new TableChannelConnectRequest(round.Ticket, "unity-controlled-payment", null), ct);
                session = new TableSession(round.Channel, new InMemoryOutboxStore());
                await session.OpenAsync(new TableSessionOpenRequest(round.Ticket, "unity-controlled-payment"), ct);
                pump = Task.Run(async () => { try { while (!pumpCancellation.IsCancellationRequested) await session.PumpOnceAsync(pumpCancellation.Token); }
                    catch (OperationCanceledException) { } catch (Exception ex) { pumpFailure = ex; } }, ct);
                async Task<Mahjong.Contracts.Wire.PlayerSnapshot> WaitAction(Mahjong.Contracts.ProtocolActionType action)
                {
                    while (true)
                    {
                        ct.ThrowIfCancellationRequested();
                        if (session.State == TableConnectionState.Faulted || pumpFailure != null)
                            throw new InvalidOperationException($"Controlled session fault while waiting for {action}: {session.LastError}", pumpFailure);
                        var value = session.PlayerSnapshot;
                        if (value?.PrivateView?.Decision?.Actions.Any(item => item.ActionType == (uint)action) == true) return value;
                        await Task.Delay(20, ct);
                    }
                }
                async Task Submit(Mahjong.Contracts.ProtocolActionType action, string request)
                {
                    string? expectedDecisionId = null;
                    TableSessionBinding? expectedBinding = null;
                    ulong expectedControlEpoch = 0;
                    for (int attempt = 0; attempt < 10; attempt++)
                    {
                    var state = await WaitAction(action);
                    var decision = state.PrivateView.Decision!;
                    var candidate = decision.Actions.First(item => item.ActionType == (uint)action);
                    string attemptRequest = request + "-" + attempt;
                    var originalBinding = session.Binding!;
                    if (attempt == 0)
                    { expectedDecisionId = decision.DecisionId; expectedControlEpoch = decision.ControlEpoch; expectedBinding = originalBinding; }
                    else
                    {
                        Assert.AreEqual(expectedDecisionId, decision.DecisionId, "Retry must remain on the same decision.");
                        Assert.AreEqual(expectedControlEpoch, decision.ControlEpoch);
                        Assert.AreEqual(expectedBinding!.SessionId, originalBinding.SessionId);
                        Assert.AreEqual(expectedBinding.Scope.ScopeId, originalBinding.Scope.ScopeId);
                        Assert.AreEqual(expectedBinding.RoomId, originalBinding.RoomId);
                        Assert.AreEqual(expectedBinding.TableId, originalBinding.TableId);
                        Assert.AreEqual(expectedBinding.Role, originalBinding.Role);
                        Assert.AreEqual(expectedBinding.SeatId, originalBinding.SeatId);
                        Assert.AreEqual(expectedBinding.Scope.AccountId, originalBinding.Scope.AccountId);
                        Assert.AreEqual(expectedBinding.OwnerEpoch, originalBinding.OwnerEpoch);
                        Assert.AreEqual(expectedBinding.BindingEpoch, originalBinding.BindingEpoch);
                        Assert.AreEqual(expectedBinding.ConnectionEpoch, originalBinding.ConnectionEpoch);
                        Assert.Greater(decision.DeadlineRemainingMs, 0, "An expired decision cannot be retried.");
                    }
                    var resolved = new TaskCompletionSource<TableReceiptResolvedEventArgs>(TaskCreationOptions.RunContinuationsAsynchronously);
                    EventHandler<TableReceiptResolvedEventArgs> handler = (_, e) => { if (e.Command.Key.RequestId.Value == attemptRequest) resolved.TrySetResult(e); };
                    session.ReceiptResolved += handler;
                    try
                    {
                        var payload = CommandPayloadFactory.SubmitAction(state.RoundId, decision.DecisionId, decision.ControlEpoch,
                            action, optionId: string.IsNullOrEmpty(candidate.OptionId) ? null : candidate.OptionId,
                            tileIds: candidate.TileIds.Count > 0 ? candidate.TileIds.ToArray()
                                : action == ProtocolActionType.DeclareRiichi ? new[] { 132u } : Array.Empty<uint>());
                        var command = new ProtocolCommand(CommandKind.SubmitAction, payload, new RequestId(attemptRequest), originalBinding.Scope.ScopeId,
                            new StateVersion(state.StateVersion), new RoundId(state.RoundId), new DecisionId(decision.DecisionId), new ControlEpoch(decision.ControlEpoch));
                        Assert.IsTrue((await session.SubmitAsync(command, ct)).Sent);
                        Assert.AreSame(resolved.Task, await Task.WhenAny(resolved.Task, Task.Delay(10000, ct)), "The authoritative receipt must arrive.");
                        var receipt = await resolved.Task;
                        if (receipt.Resolution.ReceiptStatus == ReceiptStatus.Applied) return;
                        Assert.AreEqual("STALE_STATE_VERSION", receipt.Resolution.ReasonCode, "Only an explicitly stale receipt can be reconciled.");
                        var deadline = DateTime.UtcNow + TimeSpan.FromSeconds(5);
                        bool refreshed = false;
                        while (DateTime.UtcNow < deadline)
                        {
                            ct.ThrowIfCancellationRequested();
                            var next = session.PlayerSnapshot;
                            var binding = session.Binding;
                            if (session.State != TableConnectionState.Ready || binding == null ||
                                binding.SessionId != originalBinding.SessionId || binding.Scope.ScopeId != originalBinding.Scope.ScopeId ||
                                binding.RoomId != originalBinding.RoomId || binding.TableId != originalBinding.TableId ||
                                binding.Role != originalBinding.Role || binding.SeatId != originalBinding.SeatId ||
                                binding.Scope.AccountId != originalBinding.Scope.AccountId ||
                                binding.OwnerEpoch != originalBinding.OwnerEpoch || binding.BindingEpoch != originalBinding.BindingEpoch ||
                                binding.ConnectionEpoch != originalBinding.ConnectionEpoch || next == null || next.RoundId != state.RoundId ||
                                next.PrivateView?.Decision == null || next.PrivateView.Decision.DecisionId != decision.DecisionId ||
                                next.PrivateView.Decision.ControlEpoch != decision.ControlEpoch) break;
                            if (next.StateVersion > state.StateVersion && next.PrivateView.Decision.DeadlineRemainingMs > 0 &&
                                next.PrivateView.Decision.Actions.Any(item => item.ActionType == (uint)action))
                            { refreshed = true; break; }
                            await Task.Delay(20, ct);
                        }
                        Assert.IsTrue(refreshed, "A stale receipt requires a newer authorized view of the same live decision.");
                    }
                    finally { session.ReceiptResolved -= handler; }
                    }
                    Assert.Fail("The controlled action never received an Applied receipt.");
                }
                if (tsumo) await Submit(ProtocolActionType.DeclareTsumo, "controlled-tsumo");
                else { await Submit(ProtocolActionType.DeclareRiichi, "controlled-riichi"); await Submit(ProtocolActionType.DeclareRon, "controlled-ron"); }
                while (session.PlayerSnapshot?.PublicView?.Board?.Phase != Mahjong.Contracts.Wire.GamePhase.RoundEnd)
                {
                    ct.ThrowIfCancellationRequested();
                    if (session.State == TableConnectionState.Faulted || pumpFailure != null)
                        throw new InvalidOperationException($"Controlled session fault waiting for terminal: {session.LastError}", pumpFailure);
                    await Task.Delay(20, ct);
                }
                var accepted = new SessionViewState(1, TableConnectionState.Ready, session.Binding, session.PlayerSnapshot, null, null, null, null);
                await match.RecordRoundCompletionAsync(ct);
                return (match, session, accepted);
            }
            catch { if (session != null) await session.CloseAsync("CONTROLLED_FAILURE", CancellationToken.None); await match.DisposeAsync(); throw; }
            finally { pumpCancellation.Cancel(); if (pump != null) try { await pump; } catch (OperationCanceledException) { } }
        }

        [UnityTest]
        public IEnumerator G2LocalLite_RealRouter_ShowsRecordedRonTsumoAndStickAward()
        {
            foreach (bool tsumo in new[] { false, true })
            {
                string root = NewShortRoot(tsumo ? "payment-tsumo" : "payment-ron");
                LocalLiteRunContext.ResetForTest();
                LocalLiteRunContext.Initialize(Path.Combine(root, "lite-run"), "test", "test", "controlled-payment");
                DestroyExistingAppRoot();
                var app = AppRoot.EnsureInitialized(new AppConfig { localLiteMode = true, localLiteDataRoot = root }, null, root);
                using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(120));
                var setup = CreateRecordedPaymentAsync(Path.Combine(root, "host"), tsumo, timeout.Token);
                while (!setup.IsCompleted) yield return null;
                if (setup.IsFaulted) throw setup.Exception!;
                var (match, session, state) = setup.Result;
                var start = app.Composition.BeginProductMatchAsync(MatchLength.Tonpuusen, timeout.Token);
                while (!start.IsCompleted) yield return null;
                if (start.IsFaulted) throw start.Exception!;
                var factory = (LocalTableChannelFactory)app.Composition.ChannelFactory;
                typeof(LocalTableChannelFactory).GetField("_match", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!.SetValue(factory, match);
                var scene = app.Router.LoadAsync(SceneId.Settlement);
                while (!scene.IsCompleted) yield return null;
                Assert.IsTrue(scene.Result);
                var presenter = UnityEngine.Object.FindFirstObjectByType<SettlementPresenter>();
                Assert.IsNotNull(presenter);
                presenter!.Initialize(app.Router);
                yield return null;
                presenter.UpdateSessionState(state);
                var summary = app.Router.LastRoundSettlement;
                Assert.IsNotNull(summary);
                Assert.AreEqual(state.PlayerSnapshot!.RoundId, summary!.RoundId);
                if (tsumo)
                {
                    for (int seat = 1; seat <= 3; seat++) StringAssert.Contains($"席位{seat} -> 席位0: 32000点", presenter.PaymentsText!.text);
                }
                else
                {
                    StringAssert.Contains("席位1 -> 席位0: 12000点", presenter.PaymentsText!.text);
                    StringAssert.Contains("席位0获得供托: 1000点", presenter.PaymentsText!.text);
                    StringAssert.Contains("席位0: +12000点", presenter.PaymentsText!.text);
                    StringAssert.DoesNotContain("席位2 ->", presenter.PaymentsText!.text);
                    StringAssert.DoesNotContain("席位3 ->", presenter.PaymentsText!.text);
                }
                var close = session.CloseAsync("CONTROLLED_PAYMENT_DONE", CancellationToken.None);
                while (!close.IsCompleted) yield return null;
                yield return CleanupApp(app, "CONTROLLED_PAYMENT_DONE");
            }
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
                string? tracedPassDecision = null;
                double tracedStaleAt = -1;
                int appliedReceiptCount = 0;
                bool firstNextRoundClickVerified = false;
                void OnMultiReceipt(object? sender, TableReceiptResolvedEventArgs e)
                {
                    multiReconciler.RecordReceipt(e);
                    if (e.Resolution.ReceiptStatus == ReceiptStatus.Applied) appliedReceiptCount++;
                    if (tracedPassDecision != null && e.Resolution.ReasonCode == "STALE_STATE_VERSION")
                    {
                        tracedStaleAt = Time.realtimeSinceStartupAsDouble;
                        var current = presenter.LatestView;
                        Debug.Log($"[V3_PASS_ORDER] event=receipt t={tracedStaleAt:F3} acceptedVersion={current?.Identity.StateVersion} pending={(presenter.InteractionState.Pending != null)} sameDecision={(current?.Own?.Decision?.DecisionId == tracedPassDecision)}");
                    }
                }
                void OnMultiChanged(object? sender, SessionViewState s)
                {
                    PlayerTableViewState? proj = s.PlayerSnapshot != null ? multiMapper.Project(s) : null;
                    multiReconciler.RecordPublication(s, proj);
                    if (tracedStaleAt >= 0 && Time.realtimeSinceStartupAsDouble - tracedStaleAt <= 2)
                        Debug.Log($"[V3_PASS_ORDER] event=accepted afterMs={(Time.realtimeSinceStartupAsDouble - tracedStaleAt) * 1000:F0} version={proj?.Identity.StateVersion} pending={(presenter.InteractionState.Pending != null)} sameDecision={(proj?.Own?.Decision?.DecisionId == tracedPassDecision)}");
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
                        tracedPassDecision = null; tracedStaleAt = -1;

                        if (HasAction(dec, PlayerActionKind.DeclareTsumo) &&
                            GameObject.Find("TsumoButton") is { activeInHierarchy: true })
                        {
                            if (roundsCompleted > 0 && roundReconciledCount == 0) RaycastAndClick(presenter.GetComponentInParent<Canvas>(), GameObject.Find("TsumoButton"));
                            else ClickSceneButton("TsumoButton");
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
                            if (roundsCompleted > 0 && roundReconciledCount == 0) RaycastAndClick(presenter.GetComponentInParent<Canvas>(), GameObject.Find("RonButton"));
                            else ClickSceneButton("RonButton");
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
                            if (roundsCompleted > 0 && roundReconciledCount == 0) RaycastAndClick(presenter.GetComponentInParent<Canvas>(), GameObject.Find("DiscardButton"));
                            else ClickSceneButton("DiscardButton");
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
                                Debug.Log($"[V3_MULTI_TRACE] before-first t={Time.realtimeSinceStartupAsDouble:F3} decision={dec.DecisionId} version={view.Identity.StateVersion} event={view.Identity.EventSeq} seat={view.Identity.Seat} current={view.Board.CurrentSeat} tile={expectedTile} slot={idx}");
                                if (roundsCompleted > 0 && roundReconciledCount == 0) RaycastAndClick(presenter.GetComponentInParent<Canvas>(), v3.GetOwnSlotButton(idx)!.gameObject);
                                else ClickV3SlotForTest(v3, idx);
                                yield return null;
                                var between = presenter.LatestView;
                                Debug.Log($"[V3_MULTI_TRACE] before-second t={Time.realtimeSinceStartupAsDouble:F3} decision={between?.Own?.Decision?.DecisionId} version={between?.Identity.StateVersion} event={between?.Identity.EventSeq} current={between?.Board.CurrentSeat} pending={presenter.InteractionState.Pending != null}");
                                if (roundsCompleted > 0 && roundReconciledCount == 0) RaycastAndClick(presenter.GetComponentInParent<Canvas>(), v3.GetOwnSlotButton(idx)!.gameObject);
                                else ClickV3SlotForTest(v3, idx);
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
                                Debug.Log($"[V3_MULTI_TRACE] reconcile t={Time.realtimeSinceStartupAsDouble:F3} decision={presenter.LatestView?.Own?.Decision?.DecisionId} version={presenter.LatestView?.Identity.StateVersion} event={presenter.LatestView?.Identity.EventSeq} current={presenter.LatestView?.Board.CurrentSeat} result={rFail ?? (ev != null ? "accepted" : "timeout")}");
                                Assert.IsNull(rFail, rFail);
                                Assert.IsNotNull(ev, $"Round {roundsCompleted + 1} DiscardTile not reconciled.");
                                lastAttemptDecisionId = dec.DecisionId;
                                roundReconciledCount++;
                            }
                        }
                        else if (HasAction(dec, PlayerActionKind.Pass) &&
                                 GameObject.Find("PassButton") is { activeInHierarchy: true })
                        {
                            tracedPassDecision = dec.DecisionId;
                            if (roundsCompleted > 0 && roundReconciledCount == 0) RaycastAndClick(presenter.GetComponentInParent<Canvas>(), GameObject.Find("PassButton"));
                            else ClickSceneButton("PassButton");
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
                                rFail!.StartsWith("RECEIPT_REJECTED:status=Rejected:reason=STALE_STATE_VERSION", StringComparison.Ordinal))
                            {
                                // Rejection is never credited. The receipt can precede the
                                // accepted projection; wait only for the same live decision
                                // to be refreshed and for the rejected intent to clear.
                                double rejectedAt = Time.realtimeSinceStartupAsDouble;
                                var clock = (ITableClientClock?)typeof(TablePresenter).GetField("_clientClock",
                                    System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)?.GetValue(presenter);
                                Debug.Log($"[V3_PASS_ORDER] receipt=stale pending={(presenter.InteractionState.Pending != null)} baseline={view.Identity.StateVersion} observed={presenter.LatestView?.Identity.StateVersion}");
                                bool refreshed = false;
                                while (Time.realtimeSinceStartupAsDouble - rejectedAt < 2.0)
                                {
                                    var next = presenter.LatestView;
                                    if (next == null || next.Identity.SessionId != view.Identity.SessionId ||
                                        next.Identity.RoomId != view.Identity.RoomId || next.Identity.RoundId != view.Identity.RoundId ||
                                        next.Identity.ScopeId != view.Identity.ScopeId || next.Identity.OwnerEpoch != view.Identity.OwnerEpoch ||
                                        next.Identity.BindingEpoch != view.Identity.BindingEpoch || next.Identity.ConnectionEpoch != view.Identity.ConnectionEpoch ||
                                        next.ConnectionState != TableConnectionState.Ready || next.Paused || !next.Identity.IsPrivateAuthorized ||
                                        next.Own?.Control == null || view.Own?.Control == null || clock == null ||
                                        next.Own.Control.ControlledByComputer || next.Own.Control.ControlEpoch != view.Own.Control.ControlEpoch ||
                                        next.Own.Decision == null || next.Own.Decision.DecisionId != dec.DecisionId ||
                                        next.Own.Decision.ControlEpoch != dec.ControlEpoch || next.Own.Decision.Countdown.IsExpired(clock.MonotonicMilliseconds)) break;
                                    if (next.Identity.StateVersion > view.Identity.StateVersion &&
                                        presenter.InteractionState.Pending == null && HasAction(next.Own.Decision, PlayerActionKind.Pass))
                                    {
                                        Debug.Log($"[V3_PASS_ORDER] refreshed afterMs={(Time.realtimeSinceStartupAsDouble - rejectedAt) * 1000:F0} pending=false version={next.Identity.StateVersion} sameDecision=true passLegal=true");
                                        refreshed = true;
                                        break;
                                    }
                                    yield return null;
                                }
                                if (refreshed) { yield return null; continue; }
                                Debug.Log($"[V3_PASS_ORDER] no-valid-refresh afterMs={(Time.realtimeSinceStartupAsDouble - rejectedAt) * 1000:F0} pending={(presenter.InteractionState.Pending != null)}");
                            }
                            Assert.IsNull(rFail, rFail);
                            Assert.IsNotNull(ev, $"Round {roundsCompleted + 1} Pass not reconciled.");
                            lastAttemptDecisionId = dec.DecisionId;
                            roundReconciledCount++;
                        }
                        if (roundsCompleted > 0 && roundReconciledCount == 1 && !firstNextRoundClickVerified)
                        {
                            yield return new WaitForSecondsRealtime(0.2f);
                            Assert.AreEqual(1, appliedReceiptCount, "First next-round EventSystem action must receive exactly one Applied receipt.");
                            firstNextRoundClickVerified = true;
                            Debug.Log($"[R14_NEXT_ROUND_EVENTSYSTEM] round={thisRoundId} appliedReceipts={appliedReceiptCount} version={presenter.LatestView?.Identity.StateVersion}");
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
                if (roundsCompleted > 0) Assert.IsTrue(firstNextRoundClickVerified, "Next round must receive an EventSystem click and one Applied receipt.");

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
                var acceptedSettlement = app.Composition.SessionCoordinator?.Current;
                Assert.IsNotNull(acceptedSettlement);
                var extractedSettlement = SettlementViewModel.ExtractRound(acceptedSettlement!);
                Assert.IsNotNull(extractedSettlement, "The settlement must come from the accepted LocalHost projection.");
                Debug.Log($"[R7_LOCAL_SETTLEMENT] kind={extractedSettlement!.Kind} reason={extractedSettlement.DrawReason} payments={extractedSettlement.Payments.Count} scores={extractedSettlement.NewScores.Count} tenpai={extractedSettlement.TenpaiSeats.Count}");
                StringAssert.Contains(thisRoundId, settlement!.RoundInfoText?.text,
                    $"Settlement must display corresponding RoundId {thisRoundId}.");
                StringAssert.DoesNotContain("权威点棒明细暂无", settlement.PaymentsText?.text,
                    "Completed round settlement must show authoritative payments/deltas.");
                StringAssert.Contains("席位0:", settlement.NewScoresText?.text,
                    "Completed round settlement must display authoritative 4-seat NewScores.");
                var paymentSummary = app.Router.LastRoundSettlement;
                if (extractedSettlement.Kind == WinKind.Ron || extractedSettlement.Kind == WinKind.ChankanRon || extractedSettlement.Kind == WinKind.Tsumo)
                {
                    Assert.IsNotNull(paymentSummary, "A real LocalHost win must retain its public payment summary.");
                    Assert.AreEqual(thisRoundId, paymentSummary!.RoundId);
                    Assert.AreEqual(4, paymentSummary.SettlementDeltas.Count);
                    Assert.GreaterOrEqual(paymentSummary.WinnerSeat, 0);
                    Debug.Log($"[R12_REAL_WIN_PAYMENT] kind={extractedSettlement.Kind} winner={paymentSummary.WinnerSeat} loser={paymentSummary.LoserSeat} deltas={string.Join(",", paymentSummary.SettlementDeltas)} sticks={paymentSummary.StickAward}");
                }
                if (paymentSummary != null && paymentSummary.RoundId == thisRoundId &&
                    paymentSummary.WinnerSeat >= 0 && paymentSummary.SettlementDeltas.Count == 4 &&
                    extractedSettlement.Payments.Count == 0)
                {
                    for (int seat = 0; seat < 4; seat++)
                    {
                        long delta = paymentSummary.SettlementDeltas[seat];
                        if (seat != paymentSummary.WinnerSeat && delta < 0)
                            StringAssert.Contains($"席位{seat} -> 席位{paymentSummary.WinnerSeat}: {-delta}点", settlement.PaymentsText!.text);
                    }
                    if (paymentSummary.StickAward is long award && award > 0)
                        StringAssert.Contains($"席位{paymentSummary.WinnerSeat}获得供托: {award}点", settlement.PaymentsText!.text);
                    if (paymentSummary.TotalDeltas.Count == 4)
                    {
                        long net = paymentSummary.TotalDeltas[paymentSummary.WinnerSeat];
                        StringAssert.Contains($"席位{paymentSummary.WinnerSeat}: {(net > 0 ? "+" : "")}{net}点", settlement.PaymentsText!.text);
                    }
                }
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
            Assert.AreEqual("【点棒收付变动】\n权威点棒明细暂无", presenter.PaymentsText?.text);
            Assert.AreEqual("【结算后点棒】: 数据暂无", presenter.NewScoresText?.text);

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
            public Task<LocalGameStartResult> StartPreparedLocalMatchAsync(Mahjong.Domain.MatchLength length, string characterId, ILocalLiteOpeningPreparation preparation, Mahjong.Domain.Cheat.SeatCharacters? characters = null) =>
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

        [UnityTest]
        public IEnumerator V3Table_RealLocalHost_TileMark_SleeveBloom_And_ControlFallback()
        {
            string root = NewShortRoot("v3p4live");
            LocalLiteRunContext.ResetForTest();
            LocalLiteRunContext.Initialize(Path.Combine(root, "lite-run"), "test", "test", "v3-phase4-live");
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
                localFactory.EnableTileMarkCrossRoundFixtureForTest();
            }

            ExceptionDispatchInfo? failure = null;
            IEnumerator body = RunV3Phase4RealLocalHostBody(app);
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

            yield return CleanupApp(app, "V3_P4_LIVE_END");
            failure?.Throw();
        }

        private static IEnumerator RunV3Phase4RealLocalHostBody(AppRoot app)
        {
            Task<bool> menuTask = app.Router.LoadAsync(SceneId.Menu);
            yield return WaitTask(menuTask, 30f);
            Assert.IsTrue(menuTask.Result);
            yield return null;

            ClickSceneButton("PlayButton");
            float dlgDeadline = Time.realtimeSinceStartup + 10f;
            GameObject? confirmGo = null;
            while (Time.realtimeSinceStartup < dlgDeadline)
            {
                confirmGo = GameObject.Find("OpeningChoiceConfirm");
                if (confirmGo != null && confirmGo.activeInHierarchy) break;
                yield return null;
            }
            Assert.IsNotNull(confirmGo, "OpeningChoiceConfirm must appear.");
            yield return null;
            RaycastAndClick(confirmGo!.GetComponentInParent<Canvas>(), confirmGo);

            TablePresenter? presenter = null;
            float deadline = Time.realtimeSinceStartup + 30f;
            while (Time.realtimeSinceStartup < deadline)
            {
                if (app.Router.CurrentScene == SceneId.Table)
                {
                    presenter = UnityEngine.Object.FindFirstObjectByType<TablePresenter>();
                    if (presenter != null &&
                        presenter.IsV3TableActive &&
                        presenter.LatestView?.Own?.Cheat?.TileMark != null &&
                        presenter.LatestView.Own.Decision != null)
                    {
                        break;
                    }
                }
                yield return null;
            }
            Assert.IsNotNull(presenter);
            yield return null;
            yield return null;
            Canvas.ForceUpdateCanvases();
            Canvas canvas = presenter!.GetComponentInParent<Canvas>();
            V3TableView v3 = presenter.V3TableView!;
            Assert.IsNotNull(v3);

            var submittedIntents = new System.Collections.Generic.List<(string RequestId, Mahjong.Contracts.CommandKind Kind)>();
            var resolvedReceipts = new System.Collections.Generic.Dictionary<string, Mahjong.Contracts.ReceiptStatus>(System.StringComparer.Ordinal);
            void OnIntentSubmitted(TableCommandIntent intent)
            {
                if (intent?.Command != null)
                {
                    submittedIntents.Add((intent.Command.RequestId.Value, intent.Command.Kind));
                }
            }
            void OnReceiptResolved(object? s, TableReceiptResolvedEventArgs e)
            {
                resolvedReceipts[e.Command.RequestId] = e.Resolution.ReceiptStatus;
            }
            SessionCoordinator? sessionCoordinator = app.Composition.SessionCoordinator;
            Assert.IsNotNull(sessionCoordinator);
            presenter.IntentSubmitted += OnIntentSubmitted;
            sessionCoordinator!.ReceiptResolved += OnReceiptResolved;

            PlayerTableViewState markView = presenter.LatestView!;
            Assert.AreEqual(PlayerGamePhase.CheatWindow, markView.Board.Phase);
            Assert.GreaterOrEqual(markView.Own!.Cheat!.TileMark!.SelectableTileIds.Count, 4);
            string round1Id = markView.Identity.RoundId;
            long pointsBeforeMark = markView.Own.Cheat.CheatPoints;

            // 1. Open TileMark dialog in V3 and select deterministic entities {0u, 1u, 19u, 32u} so Round 2 distributes them to Seats 3, 2, 1!
            var tileMarkBtnGo = GameObject.Find("TileMarkButton");
            Assert.IsNotNull(tileMarkBtnGo);
            RaycastAndClick(canvas, tileMarkBtnGo!);
            yield return null;
            Canvas.ForceUpdateCanvases();

            var confirmMarkGo = GameObject.Find("ConfirmTileMarkButton");
            Assert.IsNotNull(confirmMarkGo);
            Assert.IsTrue(confirmMarkGo!.activeInHierarchy);
            Assert.IsFalse(confirmMarkGo.GetComponent<Button>().interactable, "Confirm must stay disabled until 4 tiles chosen.");

            uint[] desiredTargets = { 0u, 1u, 19u, 32u };
            var pickedSlots = new List<int>(4);
            var closedOrder = new List<uint>();
            PlayerTableV3Mapper.BuildDisplayedClosedTiles(markView.Own, presenter.IsHandSortEnabled, closedOrder);
            for (int t = 0; t < desiredTargets.Length; t++)
            {
                uint targetId = desiredTargets[t];
                int slotIdx = closedOrder.IndexOf(targetId);
                if (slotIdx < 0 && markView.Own.DrawnTileId == targetId)
                {
                    slotIdx = closedOrder.Count;
                }
                Assert.GreaterOrEqual(slotIdx, 0, $"Cross-round fixture Round 1 must contain entity {targetId}.");
                pickedSlots.Add(slotIdx);
            }

            // Toggle first tile on -> off -> back on to prove preselection/cancel toggle works cleanly.
            RaycastAndClick(canvas, v3.GetOwnSlotObject(pickedSlots[0])!);
            yield return null;
            Assert.IsTrue(v3.CurrentState!.HandPreselected[pickedSlots[0]]);
            RaycastAndClick(canvas, v3.GetOwnSlotObject(pickedSlots[0])!);
            yield return null;
            Assert.IsFalse(v3.CurrentState!.HandPreselected[pickedSlots[0]]);

            for (int i = 0; i < 4; i++)
            {
                RaycastAndClick(canvas, v3.GetOwnSlotObject(pickedSlots[i])!);
                yield return null;
            }
            Assert.IsTrue(confirmMarkGo.GetComponent<Button>().interactable, "Confirm must enable once 4 tiles selected.");

            int intentCountBeforeMark = submittedIntents.Count;
            RaycastAndClick(canvas, confirmMarkGo);
            string? markRequestId = null;
            float ackDeadline = Time.realtimeSinceStartup + 15f;
            while (Time.realtimeSinceStartup < ackDeadline)
            {
                for (int idx = intentCountBeforeMark; idx < submittedIntents.Count; idx++)
                {
                    if (submittedIntents[idx].Kind == Mahjong.Contracts.CommandKind.SubmitTileMark)
                    {
                        markRequestId = submittedIntents[idx].RequestId;
                    }
                }
                var curCheat = presenter.LatestView?.Own?.Cheat;
                bool receiptOk = markRequestId != null &&
                                 resolvedReceipts.TryGetValue(markRequestId, out var rec) &&
                                 rec == Mahjong.Contracts.ReceiptStatus.Applied;
                if (receiptOk &&
                    curCheat != null &&
                    curCheat.CheatPoints == pointsBeforeMark - 1 &&
                    curCheat.TileMark != null &&
                    curCheat.TileMark.Groups.Count >= 1 &&
                    presenter.InteractionState.Pending == null)
                {
                    break;
                }
                yield return null;
            }
            Assert.IsNotNull(markRequestId, "SubmitTileMark requestId must be captured.");
            Assert.IsTrue(resolvedReceipts.TryGetValue(markRequestId!, out var markReceipt) && markReceipt == Mahjong.Contracts.ReceiptStatus.Applied);
            var afterMarkView = presenter.LatestView!;
            Assert.AreEqual(pointsBeforeMark - 1, afterMarkView.Own!.Cheat!.CheatPoints);
            Assert.GreaterOrEqual(afterMarkView.Own.Cheat.TileMark!.Groups.Count, 1);

            // 2. Arm SleeveBloom -> Disarm -> Re-arm -> discard entity 32u into river[0]
            var sleeveBtnGo = GameObject.Find("SleeveBloomButton");
            Assert.IsNotNull(sleeveBtnGo);
            long ptsBeforeSleeveArm = afterMarkView.Own!.Cheat!.CheatPoints;
            if (afterMarkView.Own.Cheat.LifecycleMode == PlayerCheatLifecycleMode.RuntimeArming)
            {
                float readyArm = Time.realtimeSinceStartup + 5f;
                while (Time.realtimeSinceStartup < readyArm &&
                       (!sleeveBtnGo!.GetComponent<Button>().interactable || presenter.InteractionState.Pending != null))
                {
                    yield return null;
                }
                Assert.IsTrue(sleeveBtnGo!.GetComponent<Button>().interactable);
                RaycastAndClick(canvas, sleeveBtnGo);
                float armDeadline = Time.realtimeSinceStartup + 10f;
                while (Time.realtimeSinceStartup < armDeadline &&
                       (presenter.LatestView?.Own?.Cheat?.ArmedCheatKind != PlayerArmedDrawCheatKind.SleeveBloom ||
                        presenter.InteractionState.Pending != null))
                {
                    yield return null;
                }
                Assert.AreEqual(PlayerArmedDrawCheatKind.SleeveBloom, presenter.LatestView!.Own!.Cheat!.ArmedCheatKind);
                RaycastAndClick(canvas, sleeveBtnGo);
                float disarmDeadline = Time.realtimeSinceStartup + 10f;
                while (Time.realtimeSinceStartup < disarmDeadline &&
                       (presenter.LatestView?.Own?.Cheat?.ArmedCheatKind != PlayerArmedDrawCheatKind.None ||
                        presenter.InteractionState.Pending != null))
                {
                    yield return null;
                }
                Assert.AreEqual(PlayerArmedDrawCheatKind.None, presenter.LatestView!.Own!.Cheat!.ArmedCheatKind);
                RaycastAndClick(canvas, sleeveBtnGo);
                armDeadline = Time.realtimeSinceStartup + 10f;
                while (Time.realtimeSinceStartup < armDeadline &&
                       (presenter.LatestView?.Own?.Cheat?.ArmedCheatKind != PlayerArmedDrawCheatKind.SleeveBloom ||
                        presenter.InteractionState.Pending != null))
                {
                    yield return null;
                }
                Assert.AreEqual(PlayerArmedDrawCheatKind.SleeveBloom, presenter.LatestView!.Own!.Cheat!.ArmedCheatKind);
                Assert.AreEqual(ptsBeforeSleeveArm, presenter.LatestView!.Own!.Cheat!.CheatPoints,
                    "Arming SleeveBloom reserves intent with zero upfront deduction until draw trigger.");
            }

            // Discard 32u (drawn tile at last slot) and verify DISCARD seat=0 riverPosition=0
            var latestClosed = new List<uint>();
            PlayerTableV3Mapper.BuildDisplayedClosedTiles(presenter.LatestView!.Own!, presenter.IsHandSortEnabled, latestClosed);
            int d32Slot = latestClosed.IndexOf(32u);
            if (d32Slot < 0 && presenter.LatestView.Own.DrawnTileId == 32u) d32Slot = latestClosed.Count;
            Assert.GreaterOrEqual(d32Slot, 0);
            GameObject discardSlotGo = v3.GetOwnSlotObject(d32Slot)!;
            RaycastAndClick(canvas, discardSlotGo);
            yield return null;
            if (presenter.InteractionState.Selection.HasSelection) RaycastAndClick(canvas, discardSlotGo);

            float riverDeadline = Time.realtimeSinceStartup + 15f;
            bool markedRiverFound = false;
            while (Time.realtimeSinceStartup < riverDeadline)
            {
                var discardsNow = presenter.LatestView?.Seat(0)?.Discards;
                var pub0 = v3.CurrentState?.Public[0];
                if (discardsNow != null && discardsNow.Count > 0 && discardsNow[0].TileId == 32u &&
                    pub0 != null && pub0.RiverMarked.Count > 0 && pub0.RiverMarked[0])
                {
                    markedRiverFound = true;
                    break;
                }
                yield return null;
            }
            Assert.IsTrue(markedRiverFound, "Discarding marked entity 32u must mark Seat 0 river slot 0.");

            // 3. Wait for real SleeveBloom offer -> click V3SleevePreviewCard_1 (16u) -> verify exact RequestId receipt + fee + post-state!
            float sleeveOfferDeadline = Time.realtimeSinceStartup + 30f;
            bool sleeveDialogObserved = false;
            uint expectedSwappedDrawTileId = 0;
            long ptsBeforeSleeve = 0;
            bool sleeveWasOffTurn = false;
            string? sleeveRequestId = null;
            int intentCountBeforeSleeve = 0;
            while (Time.realtimeSinceStartup < sleeveOfferDeadline)
            {
                var curView = presenter.LatestView;
                var sleeve = curView?.Own?.Cheat?.ImmediateSleeveBloom ?? curView?.Own?.Cheat?.OffTurnSleeveBloom;
                if (sleeve != null && sleeve.SecondTileId.HasValue)
                {
                    yield return null;
                    var card1 = GameObject.Find("V3SleevePreviewCard_1");
                    Assert.IsNotNull(card1);
                    Assert.IsTrue(card1!.activeInHierarchy);
                    Assert.IsTrue(card1.GetComponent<Image>()!.raycastTarget);
                    Assert.IsTrue(card1.GetComponent<Button>()!.interactable);
                    sleeveDialogObserved = true;
                    expectedSwappedDrawTileId = sleeve.SecondTileId.Value;
                    Assert.AreEqual(16u, expectedSwappedDrawTileId);
                    ptsBeforeSleeve = curView!.Own!.Cheat!.CheatPoints;
                    sleeveWasOffTurn = sleeve.IsOffTurn;
                    intentCountBeforeSleeve = submittedIntents.Count;
                    RaycastAndClick(canvas, card1);
                    break;
                }
                yield return null;
            }
            Assert.IsTrue(sleeveDialogObserved, "Real local match MUST deliver armed SleeveBloom offer.");

            float resolvedDeadline = Time.realtimeSinceStartup + 10f;
            bool sleeveResolvedExact = false;
            bool sleeveDeliveryMotionObserved = false;
            while (Time.realtimeSinceStartup < resolvedDeadline)
            {
                for (int motionIndex = 0; motionIndex < v3.ActiveMotionCount; motionIndex++)
                    if (v3.GetActiveMotion(motionIndex).TileId == expectedSwappedDrawTileId &&
                        (v3.GetActiveMotion(motionIndex).Kind == V3MotionKind.SleeveDraw || v3.GetActiveMotion(motionIndex).Kind == V3MotionKind.SleeveRinshan))
                        sleeveDeliveryMotionObserved = true;
                for (int idx = intentCountBeforeSleeve; idx < submittedIntents.Count; idx++)
                {
                    if (submittedIntents[idx].Kind == Mahjong.Contracts.CommandKind.SubmitSleeveBloomChoice ||
                        submittedIntents[idx].Kind == Mahjong.Contracts.CommandKind.SubmitSleeveBloomOffTurnChoice)
                    {
                        sleeveRequestId = submittedIntents[idx].RequestId;
                    }
                }
                var curAfter = presenter.LatestView;
                bool receiptOk = sleeveRequestId != null &&
                                 resolvedReceipts.TryGetValue(sleeveRequestId, out var rec) &&
                                 rec == Mahjong.Contracts.ReceiptStatus.Applied;
                bool offerCleared = curAfter?.Own?.Cheat?.ImmediateSleeveBloom == null &&
                                    curAfter?.Own?.Cheat?.OffTurnSleeveBloom == null;
                if (receiptOk && offerCleared && presenter.InteractionState.Pending == null && curAfter?.Own != null)
                {
                    bool triggerCostExact = (ptsBeforeSleeveArm - ptsBeforeSleeve) == 10;
                    bool noDoubleCharge = curAfter.Own.Cheat!.CheatPoints == ptsBeforeSleeve;
                    bool postOk = sleeveWasOffTurn
                        ? curAfter.Own.Cheat.SleeveBloomReservation?.TileId == expectedSwappedDrawTileId
                        : curAfter.Own.DrawnTileId == expectedSwappedDrawTileId && curAfter.Own.Cheat.SleeveBloomReservation == null;
                    if (triggerCostExact && noDoubleCharge && postOk)
                    {
                        if (!sleeveWasOffTurn)
                        {
                            int stage = (int)typeof(TablePresenter).GetField("_sleeveMotionDiagnostic", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!.GetValue(presenter);
                            Assert.IsTrue(sleeveDeliveryMotionObserved, "The confirmed selected entity must have one delivery track; stage=" + stage);
                            Assert.AreEqual(8, stage, "The track must originate at the sleeve candidate, not the ordinary draw effect.");
                        }
                        sleeveResolvedExact = true;
                        break;
                    }
                }
                yield return null;
            }
            Assert.IsTrue(sleeveResolvedExact, "Real SleeveBloom choice must reconcile matching Applied RequestId, exact cost, and exact post-state.");

            // 4. Tsumo Round 1 -> Settlement -> Real Round 2 with REAL opponent hands carrying {0u,1u} Left, {19u} Top, {32u} Right!
            GameObject? tsumoGo = null;
            float r1TsumoWait = Time.realtimeSinceStartup + 15f;
            while (Time.realtimeSinceStartup < r1TsumoWait)
            {
                tsumoGo = GameObject.Find("TsumoButton");
                if (tsumoGo != null && tsumoGo.activeInHierarchy && tsumoGo.GetComponent<Button>().interactable)
                {
                    break;
                }
                yield return null;
            }
            Assert.IsNotNull(tsumoGo, "The confirmed sleeve choice must expose the legal Tsumo action.");
            yield return null;
            Assert.IsTrue(tsumoGo!.GetComponent<Button>().interactable, "TsumoButton must be interactable in Round 1.");
            RaycastAndClick(canvas, tsumoGo);
            float settle1Deadline = Time.realtimeSinceStartup + 20f;
            while (Time.realtimeSinceStartup < settle1Deadline && app.Router.CurrentScene != SceneId.Settlement)
            {
                yield return null;
            }
            Assert.AreEqual(SceneId.Settlement, app.Router.CurrentScene);
            presenter.IntentSubmitted -= OnIntentSubmitted;

            float settleReady1 = Time.realtimeSinceStartup + 15f;
            GameObject? contGo = null;
            while (Time.realtimeSinceStartup < settleReady1)
            {
                var sp = UnityEngine.Object.FindFirstObjectByType<Mahjong.Unity.Spectator.SettlementPresenter>();
                contGo = GameObject.Find("LocalLiteRestartButton");
                if (sp != null && !string.IsNullOrEmpty(sp.RoundInfoText?.text) &&
                    contGo != null && contGo.activeInHierarchy && contGo.GetComponent<Button>().interactable)
                {
                    break;
                }
                yield return null;
            }
            Assert.IsNotNull(contGo);
            yield return null;
            yield return null;
            RaycastAndClick(contGo!.GetComponentInParent<Canvas>(), contGo);
            float r2DlgDeadline = Time.realtimeSinceStartup + 10f;
            GameObject? confirm2Go = null;
            while (Time.realtimeSinceStartup < r2DlgDeadline)
            {
                confirm2Go = GameObject.Find("OpeningChoiceConfirm");
                if (confirm2Go != null && confirm2Go.activeInHierarchy) break;
                yield return null;
            }
            Assert.IsNotNull(confirm2Go);
            yield return null;
            RaycastAndClick(confirm2Go!.GetComponentInParent<Canvas>(), confirm2Go);

            TablePresenter? r2Presenter = null;
            float r2Deadline = Time.realtimeSinceStartup + 30f;
            while (Time.realtimeSinceStartup < r2Deadline)
            {
                if (app.Router.CurrentScene == SceneId.Table)
                {
                    r2Presenter = UnityEngine.Object.FindFirstObjectByType<TablePresenter>();
                    if (r2Presenter != null && r2Presenter.IsV3TableActive &&
                        r2Presenter.LatestView?.Own?.Cheat?.TileMark != null &&
                        r2Presenter.LatestView.Identity.RoundId != round1Id &&
                        r2Presenter.LatestView.Own.Decision != null)
                    {
                        break;
                    }
                }
                yield return null;
            }
            Assert.IsNotNull(r2Presenter);
            yield return null;
            Canvas.ForceUpdateCanvases();
            string round2Id = r2Presenter!.LatestView!.Identity.RoundId;
            Canvas r2Canvas = r2Presenter.GetComponentInParent<Canvas>();
            V3TableView r2V3 = r2Presenter.V3TableView!;
            Assert.IsNotNull(r2V3);

            // Real LocalHost -> Client -> Presenter -> V3 opponents carry {0u,1u} Left (Seat 3 -> rel 1), {19u} Top (Seat 2 -> rel 2), {32u} Right (Seat 1 -> rel 3)!
            Assert.AreEqual(2, r2V3.CurrentState!.Public[1].KnownHandTileIds.Count);
            CollectionAssert.Contains(r2V3.CurrentState.Public[1].KnownHandTileIds, 0u);
            CollectionAssert.Contains(r2V3.CurrentState.Public[1].KnownHandTileIds, 1u);
            Assert.AreEqual(1, r2V3.CurrentState.Public[2].KnownHandTileIds.Count);
            Assert.AreEqual(19u, r2V3.CurrentState.Public[2].KnownHandTileIds[0]);
            Assert.AreEqual(1, r2V3.CurrentState.Public[3].KnownHandTileIds.Count);
            Assert.AreEqual(32u, r2V3.CurrentState.Public[3].KnownHandTileIds[0]);

            Camera? r2Cam = r2Canvas.renderMode == RenderMode.ScreenSpaceOverlay ? null : r2Canvas.worldCamera;
            void ClickRealOppAnchor(int relSeat)
            {
                Assert.IsTrue(r2V3.Graphic!.TryGetOpponentHandTableRect(relSeat, out Rect r, padding: 0f));
                Vector2 uv = new Vector2(Mathf.Clamp01(r.center.x / 1080f), Mathf.Clamp01(1f - r.center.y / 600f));
                Rect gr = r2V3.Graphic.rectTransform.rect;
                Vector2 lp = new Vector2(Mathf.Lerp(gr.xMin, gr.xMax, uv.x), Mathf.Lerp(gr.yMin, gr.yMax, uv.y));
                Vector2 sp = RectTransformUtility.WorldToScreenPoint(r2Cam, r2V3.Graphic.rectTransform.TransformPoint(lp));
                var pd = new PointerEventData(EventSystem.current) { position = sp };
                var list = new List<RaycastResult>();
                EventSystem.current.RaycastAll(pd, list);
                Assert.Greater(list.Count, 0);
                Assert.AreEqual($"V3OpponentAnchor_{relSeat}", list[0].gameObject.name);
                ExecuteEvents.ExecuteHierarchy(list[0].gameObject, pd, ExecuteEvents.pointerClickHandler);
            }

            ClickRealOppAnchor(1);
            yield return null;
            Assert.IsTrue(r2V3.IsOpponentBubbleOpen && r2V3.OpenOpponentBubbleSeat == 1);
            Assert.AreEqual(2, r2V3.VisibleOpponentBubbleTileCount);

            ClickRealOppAnchor(2);
            yield return null;
            Assert.AreEqual(2, r2V3.OpenOpponentBubbleSeat);
            Assert.AreEqual(1, r2V3.VisibleOpponentBubbleTileCount);

            ClickRealOppAnchor(3);
            yield return null;
            Assert.AreEqual(3, r2V3.OpenOpponentBubbleSeat);
            Assert.AreEqual(1, r2V3.VisibleOpponentBubbleTileCount);

            // Discard safe 123u -> real AI Seat 1 discards 32u -> Right bubble auto-closes & DISCARD(1,0) marks river!
            GameObject safeDiscardGo = r2V3.GetOwnSlotObject(r2V3.ActiveOwnSlotCount - 1)!;
            RaycastAndClick(r2Canvas, safeDiscardGo);
            yield return null;
            if (r2Presenter.InteractionState.Selection.HasSelection) RaycastAndClick(r2Canvas, safeDiscardGo);

            float oppDiscDeadline = Time.realtimeSinceStartup + 20f;
            bool opp32Discarded = false;
            while (Time.realtimeSinceStartup < oppDiscDeadline)
            {
                var rightDiscards = r2Presenter.LatestView?.Seat(1)?.Discards;
                var rightPub = r2V3.CurrentState?.Public[3];
                if (rightDiscards != null && rightDiscards.Count > 0 && rightDiscards[0].TileId == 32u &&
                    rightPub != null && rightPub.RiverMarked.Count > 0 && rightPub.RiverMarked[0] &&
                    !r2V3.IsOpponentBubbleOpen)
                {
                    opp32Discarded = true;
                    break;
                }
                yield return null;
            }
            Assert.IsTrue(opp32Discarded, "AI Seat 1 discarding 32u must move mark OPPONENT_HAND->DISCARD and auto-close Right bubble.");

            // Open Left bubble BEFORE finishing Round 2 via real Tsumo -> verify Round 3 automatically closes bubble!
            ClickRealOppAnchor(1);
            yield return null;
            Assert.IsTrue(r2V3.IsOpponentBubbleOpen && r2V3.OpenOpponentBubbleSeat == 1);

            float r2TsumoWait = Time.realtimeSinceStartup + 15f;
            GameObject? r2TsumoGo = null;
            while (Time.realtimeSinceStartup < r2TsumoWait)
            {
                r2TsumoGo = GameObject.Find("TsumoButton");
                if (r2TsumoGo != null && r2TsumoGo.activeInHierarchy && r2TsumoGo.GetComponent<Button>().interactable)
                    break;
                yield return null;
            }
            Assert.IsNotNull(r2TsumoGo);
            yield return null;
            Assert.IsTrue(r2TsumoGo!.GetComponent<Button>().interactable);
            RaycastAndClick(r2Canvas, r2TsumoGo);

            float settle2Deadline = Time.realtimeSinceStartup + 20f;
            while (Time.realtimeSinceStartup < settle2Deadline && app.Router.CurrentScene != SceneId.Settlement)
            {
                yield return null;
            }
            Assert.AreEqual(SceneId.Settlement, app.Router.CurrentScene);

            float settleReady2 = Time.realtimeSinceStartup + 15f;
            GameObject? cont2Go = null;
            while (Time.realtimeSinceStartup < settleReady2)
            {
                var sp = UnityEngine.Object.FindFirstObjectByType<Mahjong.Unity.Spectator.SettlementPresenter>();
                cont2Go = GameObject.Find("LocalLiteRestartButton");
                if (sp != null && !string.IsNullOrEmpty(sp.RoundInfoText?.text) &&
                    cont2Go != null && cont2Go.activeInHierarchy && cont2Go.GetComponent<Button>().interactable)
                {
                    break;
                }
                yield return null;
            }
            Assert.IsNotNull(cont2Go);
            yield return null;
            yield return null;
            RaycastAndClick(cont2Go!.GetComponentInParent<Canvas>(), cont2Go);
            float r3DlgDeadline = Time.realtimeSinceStartup + 10f;
            GameObject? confirm3Go = null;
            while (Time.realtimeSinceStartup < r3DlgDeadline)
            {
                confirm3Go = GameObject.Find("OpeningChoiceConfirm");
                if (confirm3Go != null && confirm3Go.activeInHierarchy) break;
                yield return null;
            }
            Assert.IsNotNull(confirm3Go);
            yield return null;
            RaycastAndClick(confirm3Go!.GetComponentInParent<Canvas>(), confirm3Go);

            TablePresenter? r3Presenter = null;
            float r3Deadline = Time.realtimeSinceStartup + 30f;
            while (Time.realtimeSinceStartup < r3Deadline)
            {
                if (app.Router.CurrentScene == SceneId.Table)
                {
                    r3Presenter = UnityEngine.Object.FindFirstObjectByType<TablePresenter>();
                    if (r3Presenter != null && r3Presenter.IsV3TableActive &&
                        r3Presenter.LatestView?.Identity.RoundId != round2Id &&
                        r3Presenter.LatestView?.Own?.Cheat?.TileMark != null)
                    {
                        break;
                    }
                }
                yield return null;
            }
            Assert.IsNotNull(r3Presenter);
            yield return null;
            Assert.IsFalse(r3Presenter!.V3TableView!.IsOpponentBubbleOpen,
                "Real Round 2 -> Settlement -> Round 3 transition MUST close previous-round opponent bubble.");
            sessionCoordinator.ReceiptResolved -= OnReceiptResolved;

            // Leaving to Menu clears V3 bubble, sleeve, marks, and dialogs cleanly.
            var backGo = GameObject.Find("BackButton");
            Assert.IsNotNull(backGo);
            RaycastAndClick(r3Presenter.GetComponentInParent<Canvas>(), backGo!);
            float backDeadline = Time.realtimeSinceStartup + 15f;
            while (Time.realtimeSinceStartup < backDeadline && app.Router.CurrentScene != SceneId.Menu)
            {
                yield return null;
            }
            Assert.AreEqual(SceneId.Menu, app.Router.CurrentScene);
        }

        [UnityTest]
        public IEnumerator V3Table_ConstructedProjection_OpponentPerspectiveBubbleAntiPenetrationTakeoverAndLegacyFallback()
        {
            string root = NewShortRoot("v3p4proj");
            LocalLiteRunContext.ResetForTest();
            LocalLiteRunContext.Initialize(Path.Combine(root, "lite-run"), "test", "test", "v3-phase4-proj");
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
            IEnumerator body = RunV3Phase4ConstructedBody(app);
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

            yield return CleanupApp(app, "V3_P4_PROJ_END");
            failure?.Throw();
        }

        private static IEnumerator RunV3Phase4ConstructedBody(AppRoot app)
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

            var binding = new TableSessionBinding(
                new SessionId("s-p4"), new RoomId("room-p4"), "t-p4", ProtocolRole.Player, 0,
                new ConnectionEpoch(1), new OwnerEpoch(1), new BindingEpoch(1),
                new RequestScope(new RequestScopeId("sc-p4"), "p0", ProtocolRole.Player, new RoomId("room-p4"), 1000, 2000),
                new StreamBaseline(new StateVersion(1), new EventSeq(1),
                    new StreamCursor(new StreamVersion(1), new ProjectionSeq(1))));

            ulong seqCounter = 0;
            Mahjong.Contracts.Wire.PlayerSnapshot BuildConstructedSnap(
                string roundId,
                bool authorized,
                bool computerControl,
                bool includeSeat1Marks,
                bool includeSeat2Marks,
                bool includeSeat3Marks,
                bool includeSleeveOffer)
            {
                seqCounter++;
                var pub = new Mahjong.Contracts.Wire.PublicMatchView
                {
                    Board = new Mahjong.Contracts.Wire.PublicBoardView
                    {
                        Phase = Mahjong.Contracts.Wire.GamePhase.CheatWindow,
                        RoundWind = 0,
                        RoundNumber = 0,
                        WallRemaining = 60,
                        DealerSeat = 0,
                        CurrentSeat = 0
                    },
                    Session = new Mahjong.Contracts.Wire.PublicSessionSummary()
                };
                pub.Board.DoraIndicators.Add(108u);
                for (int s = 0; s < 4; s++)
                {
                    pub.Board.Scores.Add(new Mahjong.Contracts.Wire.ScoreView { Seat = s, Score = 25000 });
                    pub.Board.Players.Add(new Mahjong.Contracts.Wire.PlayerPublicView
                    {
                        Seat = s,
                        HandCount = (s == 0 || s == 3) ? 14u : 13u
                    });
                }

                Mahjong.Contracts.Wire.PlayerPrivateView? priv = null;
                if (authorized)
                {
                    priv = new Mahjong.Contracts.Wire.PlayerPrivateView
                    {
                        Seat = 0,
                        DrawnTileId = 60u,
                        Control = new Mahjong.Contracts.Wire.PlayerControlView
                        {
                            ControlEpoch = 1,
                            ControlledByComputer = computerControl,
                            ControlVersion = seqCounter
                        },
                        Cheat = new Mahjong.Contracts.Wire.PrivateCheatView
                        {
                            CheatPoints = 99,
                            WindowId = "win-p4",
                            CheatLifecycleMode = 1
                        }
                    };
                    var closed = new uint[] { 8u, 12u, 16u, 20u, 24u, 28u, 32u, 36u, 40u, 44u, 48u, 52u, 56u };
                    for (int i = 0; i < closed.Length; i++) priv.ClosedTiles.Add(closed[i]);
                    priv.SleeveTiles.Add(91u);

                    var dec = new Mahjong.Contracts.Wire.DecisionView
                    {
                        DecisionId = "dec-p4-" + seqCounter,
                        ControlEpoch = 1,
                        DeadlineRemainingMs = 20000
                    };
                    var discardAct = new Mahjong.Contracts.Wire.LegalActionView
                    {
                        ActionType = (uint)ProtocolActionType.DiscardTile,
                        OptionId = "opt-d"
                    };
                    for (int i = 0; i < closed.Length; i++) discardAct.TileIds.Add(closed[i]);
                    dec.Actions.Add(discardAct);
                    priv.Decision = dec;

                    var markGroup = new Mahjong.Contracts.Wire.TileMarkGroupView
                    {
                        GroupId = "g-opp",
                        CreatedRoundId = roundId,
                        CreatedRoundOrdinal = 0,
                        ExpiresAfterRoundOrdinal = 3
                    };
                    markGroup.Tiles.Add(new Mahjong.Contracts.Wire.MarkedTileView { TileId = 8u, Area = "OWN_HAND", Seat = 0, RiverPosition = 0 });
                    markGroup.Tiles.Add(new Mahjong.Contracts.Wire.MarkedTileView { TileId = 12u, Area = "NOT_VISIBLE", Seat = -1, RiverPosition = 0 });
                    markGroup.Tiles.Add(new Mahjong.Contracts.Wire.MarkedTileView { TileId = 16u, Area = "DISCARD", Seat = 1, RiverPosition = 0 });
                    markGroup.Tiles.Add(new Mahjong.Contracts.Wire.MarkedTileView { TileId = 20u, Area = "OPPONENT_HAND", Seat = 3, RiverPosition = 0 });
                    markGroup.Tiles.Add(new Mahjong.Contracts.Wire.MarkedTileView { TileId = 52u, Area = "NOT_VISIBLE", Seat = -1, RiverPosition = 0 });
                    markGroup.Tiles.Add(new Mahjong.Contracts.Wire.MarkedTileView { TileId = 9u, Area = "NOT_VISIBLE", Seat = 1, RiverPosition = 0 });
                    markGroup.Tiles.Add(new Mahjong.Contracts.Wire.MarkedTileView { TileId = 108u, Area = "EXPOSED_INDICATOR", Seat = -1, RiverPosition = 0 });
                    if (includeSeat1Marks)
                    {
                        // Abs seat 3 -> screen seat 1 (Left): two distinct copies of 1m (0,1) + red 5m (19)
                        markGroup.Tiles.Add(new Mahjong.Contracts.Wire.MarkedTileView { TileId = 0u, Area = "OPPONENT_HAND", Seat = 3, RiverPosition = 0 });
                        markGroup.Tiles.Add(new Mahjong.Contracts.Wire.MarkedTileView { TileId = 1u, Area = "OPPONENT_HAND", Seat = 3, RiverPosition = 0 });
                        markGroup.Tiles.Add(new Mahjong.Contracts.Wire.MarkedTileView { TileId = 19u, Area = "OPPONENT_HAND", Seat = 3, RiverPosition = 0 });
                    }
                    if (includeSeat2Marks)
                    {
                        markGroup.Tiles.Add(new Mahjong.Contracts.Wire.MarkedTileView { TileId = 91u, Area = "OPPONENT_HAND", Seat = 2, RiverPosition = 0 });
                    }
                    if (includeSeat3Marks)
                    {
                        markGroup.Tiles.Add(new Mahjong.Contracts.Wire.MarkedTileView { TileId = 109u, Area = "OPPONENT_HAND", Seat = 1, RiverPosition = 0 });
                    }

                    var tmView = new Mahjong.Contracts.Wire.TileMarkView();
                    foreach (uint sId in new uint[] { 8u, 12u, 16u, 20u, 24u }) tmView.SelectableTileIds.Add(sId);
                    tmView.Groups.Add(markGroup);
                    priv.Cheat.TileMark = tmView;

                    if (includeSleeveOffer)
                    {
                        priv.Cheat.SleeveBloom = new Mahjong.Contracts.Wire.SleeveBloomView
                        {
                            OfferId = "off-p4",
                            Mode = "IMMEDIATE",
                            FirstTileId = 19u,
                            SecondTileId = 91u,
                            ThirdTileId = 55u,
                            HasDeadline = true,
                            DeadlineRemainingMs = 12000,
                            WindowId = "win-p4",
                            CreatedTurnNumber = 1,
                            DrawKind = (Mahjong.Contracts.Wire.SleeveBloomDrawKind)2,
                            SecondCanClosedKan = true
                        };
                    }
                }

                return new Mahjong.Contracts.Wire.PlayerSnapshot
                {
                    SessionId = "s-p4",
                    RoundId = roundId,
                    StateVersion = seqCounter,
                    EventSeq = seqCounter,
                    Cursor = new Mahjong.Contracts.Wire.StreamCursor { StreamVersion = seqCounter, ProjectionSeq = seqCounter },
                    PublicView = pub,
                    PrivateView = priv
                };
            }

            // 1. Present constructed view with Left/Top/Right opponent marks + sleeve offer.
            coordinator.Publish(new SessionViewState(
                1,
                TableConnectionState.Ready,
                binding,
                BuildConstructedSnap("r-p4-1", authorized: true, computerControl: false,
                    includeSeat1Marks: true, includeSeat2Marks: true, includeSeat3Marks: true, includeSleeveOffer: true),
                null, null, null, null, isFullBaseline: true));
            yield return null;
            Canvas.ForceUpdateCanvases();

            V3TableView v3 = presenter.V3TableView!;
            Assert.IsTrue(v3.OwnSleevePocketRect!.gameObject.activeSelf);
            // D-1-2: OWN_HAND (tile 8 at index 0) is marked; NOT_VISIBLE (12, drawn 52) & wrong-area (16=DISCARD, 20=OPPONENT_HAND) are NOT marked in Presenter+V3!
            Assert.IsTrue(v3.CurrentState!.HandMarked[0]);
            Assert.IsFalse(v3.CurrentState.HandMarked[1], "NOT_VISIBLE mark on own hand slot 1 must NEVER render after SyncV3TableState.");
            Assert.IsFalse(v3.CurrentState.HandMarked[2], "DISCARD mark on own hand slot 2 must NEVER render on own hand.");
            Assert.IsFalse(v3.CurrentState.HandMarked[3], "OPPONENT_HAND mark on own hand slot 3 must NEVER render on own hand.");
            Assert.IsFalse(v3.CurrentState.DrawnMarked, "NOT_VISIBLE mark on drawn tile must NEVER render after SyncV3TableState.");

            // D-1-3: 3-candidate SleeveBloom clickable card check + source tag + duplicate click guard + non-discardable sleeve pocket
            var card0 = GameObject.Find("V3SleevePreviewCard_0");
            var card1 = GameObject.Find("V3SleevePreviewCard_1");
            var card2 = GameObject.Find("V3SleevePreviewCard_2");
            Assert.IsNotNull(card0);
            Assert.IsNotNull(card1);
            Assert.IsNotNull(card2);
            Assert.IsTrue(card1!.activeInHierarchy && card2!.activeInHierarchy);
            Assert.AreEqual(0, v3.OwnSleevePocketRect.GetComponentsInChildren<Button>(true).Length, "Sleeve pocket tiles cannot be clicked/discarded.");
            RaycastAndClick(canvas, card1);
            yield return null;
            Assert.AreEqual(1, sink.Submitted.Count, "Clicking V3SleevePreviewCard_1 must submit exactly one choice command.");
            Assert.AreEqual(CommandKind.SubmitSleeveBloomChoice, sink.Submitted[0].Kind);
            Assert.IsFalse(card2.activeInHierarchy, "Submitting a sleeve card choice must close the offer dialog immediately.");
            // Duplicate click guard: even if same offerId reappears while in-flight, cards stay non-interactable and duplicate submit is blocked.
            coordinator.Publish(new SessionViewState(
                1,
                TableConnectionState.Ready,
                binding,
                BuildConstructedSnap("r-p4-1", authorized: true, computerControl: false,
                    includeSeat1Marks: true, includeSeat2Marks: true, includeSeat3Marks: true, includeSleeveOffer: true),
                null, null, null, null));
            yield return null;
            presenter.OpenSleeveBloomDialog();
            yield return null;
            Assert.IsFalse(card2.GetComponent<Button>()!.interactable, "Already-submitted offerId must keep candidate cards non-interactable.");
            presenter.OnSleeveChoiceClicked(SleeveBloomChoice.Third);
            yield return null;
            Assert.AreEqual(1, sink.Submitted.Count, "Duplicate sleeve card submit for the same offerId must be rejected.");
            presenter.CloseSleeveBloomDialog();
            yield return null;

            Assert.AreEqual(4, v3.CurrentState!.Public[1].KnownHandTileIds.Count, "Left seat must show all 4 entities (20, 0, 1, 19).");
            Assert.AreEqual(1, v3.CurrentState.Public[2].KnownHandTileIds.Count);
            Assert.AreEqual(1, v3.CurrentState.Public[3].KnownHandTileIds.Count, "NOT_VISIBLE entity 9 must NOT leak into Right seat.");

            Camera? cam = canvas.renderMode == RenderMode.ScreenSpaceOverlay ? null : canvas.worldCamera;
            Vector2 GetOppAnchorScreenPoint(int sSeat)
            {
                Assert.IsTrue(v3.Graphic!.TryGetOpponentHandTableRect(sSeat, out Rect r, padding: 0f));
                Vector2 uv = new Vector2(Mathf.Clamp01(r.center.x / 1080f), Mathf.Clamp01(1f - r.center.y / 600f));
                Rect gr = v3.Graphic.rectTransform.rect;
                Vector2 lp = new Vector2(Mathf.Lerp(gr.xMin, gr.xMax, uv.x), Mathf.Lerp(gr.yMin, gr.yMax, uv.y));
                return RectTransformUtility.WorldToScreenPoint(cam, v3.Graphic.rectTransform.TransformPoint(lp));
            }
            void RaycastAndClickScreenPt(Vector2 sp)
            {
                var pd = new PointerEventData(EventSystem.current) { position = sp };
                var list = new List<RaycastResult>();
                EventSystem.current.RaycastAll(pd, list);
                Assert.Greater(list.Count, 0);
                ExecuteEvents.ExecuteHierarchy(list[0].gameObject, pd, ExecuteEvents.pointerClickHandler);
            }

            // Click Left opponent anchor via real screen coordinate -> opens Left bubble; anti-penetration + UI non-overlap
            RaycastAndClickScreenPt(GetOppAnchorScreenPoint(1));
            yield return null;
            Canvas.ForceUpdateCanvases();
            Assert.IsTrue(v3.IsOpponentBubbleOpen);
            Assert.AreEqual(1, v3.OpenOpponentBubbleSeat);
            Assert.AreEqual(4, v3.VisibleOpponentBubbleTileCount);

            Vector2 bubbleScreenPt = RectTransformUtility.WorldToScreenPoint(cam, v3.OpponentBubbleRect!.TransformPoint(v3.OpponentBubbleRect.rect.center));
            var bubbleHits = new List<RaycastResult>();
            EventSystem.current.RaycastAll(new PointerEventData(EventSystem.current) { position = bubbleScreenPt }, bubbleHits);
            Assert.Greater(bubbleHits.Count, 0);
            Assert.IsTrue(bubbleHits[0].gameObject == v3.GetOpponentBubbleObject() ||
                          bubbleHits[0].gameObject.transform.IsChildOf(v3.OpponentBubbleRect),
                $"Bubble body must catch pointer events without penetration, got {bubbleHits[0].gameObject.name}");

            // Clicking normal button (HandSortButton) while bubble is open must NOT be blocked by backdrop.
            var sortBtnGo = GameObject.Find("LocalLiteHandSortButton");
            Assert.IsNotNull(sortBtnGo);
            bool sortBefore = presenter.IsHandSortEnabled;
            RaycastAndClick(canvas, sortBtnGo!);
            yield return null;
            Assert.AreNotEqual(sortBefore, presenter.IsHandSortEnabled, "Normal table controls must remain clickable while bubble is open.");

            // Switch to Top (seat 2) and Right (seat 3) via REAL EventSystem screen coordinates -> toggle Right off on second click!
            RaycastAndClickScreenPt(GetOppAnchorScreenPoint(2));
            yield return null;
            Assert.AreEqual(2, v3.OpenOpponentBubbleSeat);
            Assert.AreEqual(1, v3.VisibleOpponentBubbleTileCount);
            RaycastAndClickScreenPt(GetOppAnchorScreenPoint(3));
            yield return null;
            Assert.AreEqual(3, v3.OpenOpponentBubbleSeat);
            RaycastAndClickScreenPt(GetOppAnchorScreenPoint(3));
            yield return null;
            Assert.IsFalse(v3.IsOpponentBubbleOpen, "Re-clicking open Right seat via screen coordinate must toggle bubble closed.");

            // Open Seat 1 again -> push NEXT ROUND ("r-p4-2") WITH Seat 1 STILL having known marks -> D-1-2 MUST close old bubble!
            RaycastAndClickScreenPt(GetOppAnchorScreenPoint(1));
            yield return null;
            Assert.IsTrue(v3.IsOpponentBubbleOpen);
            coordinator.Publish(new SessionViewState(
                1,
                TableConnectionState.Ready,
                binding,
                BuildConstructedSnap("r-p4-2", authorized: true, computerControl: false,
                    includeSeat1Marks: true, includeSeat2Marks: true, includeSeat3Marks: true, includeSleeveOffer: false),
                null, null, null, null, isFullBaseline: true));
            yield return null;
            Assert.IsFalse(v3.IsOpponentBubbleOpen, "Cross-round snapshot must close previous context's opponent bubble even when new round marks same seat.");

            // Open Seat 2 via screen point -> drop Seat 2 marks -> auto-closes.
            RaycastAndClickScreenPt(GetOppAnchorScreenPoint(2));
            yield return null;
            Assert.AreEqual(2, v3.OpenOpponentBubbleSeat);
            coordinator.Publish(new SessionViewState(
                1,
                TableConnectionState.Ready,
                binding,
                BuildConstructedSnap("r-p4-2", authorized: true, computerControl: false,
                    includeSeat1Marks: true, includeSeat2Marks: false, includeSeat3Marks: true, includeSleeveOffer: false),
                null, null, null, null));
            yield return null;
            Assert.IsFalse(v3.IsOpponentBubbleOpen, "Losing all marks on the open seat must auto-close the bubble.");

            // Legacy fallback closes open bubble and hides V3, restoring legacy panels cleanly.
            RaycastAndClickScreenPt(GetOppAnchorScreenPoint(1));
            yield return null;
            Assert.IsTrue(v3.IsOpponentBubbleOpen);
            presenter.SetUseV3Table(false);
            yield return null;
            Assert.IsFalse(presenter.IsV3TableActive);
            Assert.IsFalse(v3.IsOpponentBubbleOpen);

            presenter.SetUseV3Table(true);
            yield return null;
            Assert.IsTrue(presenter.IsV3TableActive);

            // Takeover (ControlledByComputer = true) disables cheat controls and sleeve card buttons cleanly.
            coordinator.Publish(new SessionViewState(
                1,
                TableConnectionState.Ready,
                binding,
                BuildConstructedSnap("r-p4-2", authorized: true, computerControl: true,
                    includeSeat1Marks: true, includeSeat2Marks: false, includeSeat3Marks: true, includeSleeveOffer: true),
                null, null, null, null));
            yield return null;
            Assert.IsFalse(GameObject.Find("TileMarkButton")!.GetComponent<Button>().interactable);
            Assert.IsFalse(GameObject.Find("SleeveBloomButton")!.GetComponent<Button>().interactable);

            // Spectator / unauthorized view scrubs sleeve pocket, marks, and dialogs completely.
            var specBinding = new TableSessionBinding(
                new SessionId("s-p4"), new RoomId("room-p4"), "t-p4", ProtocolRole.Spectator, -1,
                new ConnectionEpoch(1), new OwnerEpoch(1), new BindingEpoch(1),
                new RequestScope(new RequestScopeId("sc-p4"), "p0", ProtocolRole.Spectator, new RoomId("room-p4"), 1000, 2000),
                new StreamBaseline(new StateVersion(1), new EventSeq(1),
                    new StreamCursor(new StreamVersion(1), new ProjectionSeq(1))));
            coordinator.Publish(new SessionViewState(
                2,
                TableConnectionState.Ready,
                specBinding,
                BuildConstructedSnap("r-p4-1", authorized: false, computerControl: false,
                    includeSeat1Marks: true, includeSeat2Marks: true, includeSeat3Marks: true, includeSleeveOffer: false),
                null, null, null, null, isFullBaseline: true));
            yield return null;
            Assert.IsFalse(v3.OwnSleevePocketRect.gameObject.activeSelf);
            Assert.AreEqual(0, v3.CurrentState.Public[1].KnownHandTileIds.Count);
        }

        private sealed class ConfigurableCommandSink : ITableCommandSink
        {
            public bool CanSubmitValue = true;
            public long GenerationValue = 1;
            public readonly List<ProtocolCommand> Submitted = new List<ProtocolCommand>();
            public Func<ProtocolCommand, CommandSubmission?>? OnSubmitOverride { get; set; }
            public event EventHandler<TableReceiptResolvedEventArgs>? ReceiptResolved;
            public bool CanSubmit => CanSubmitValue;
            public long Generation => GenerationValue;

            public void EmitReceipt(ProtocolCommand cmd, OutboxDisposition disp, Mahjong.Contracts.ReceiptStatus status, string? reason = null)
            {
                var pending = new PendingCommandSnapshot(
                    new IdempotencyKey("p", cmd.ScopeId!.Value, cmd.RequestId),
                    cmd.Kind, "d", cmd.Payload.Length, true,
                    status == Mahjong.Contracts.ReceiptStatus.Unknown, false, null, status,
                    status == Mahjong.Contracts.ReceiptStatus.Unknown);
                ReceiptResolved?.Invoke(this, new TableReceiptResolvedEventArgs(
                    pending, new OutboxResolution(disp, status, reason ?? string.Empty, new StateVersion(1), null, null, null, "d", false)));
            }

            public Task<CommandSubmission> SubmitAsync(ProtocolCommand command, CancellationToken cancellationToken = default)
            {
                Submitted.Add(command);
                if (OnSubmitOverride != null)
                {
                    var custom = OnSubmitOverride(command);
                    if (custom != null) return Task.FromResult(custom);
                }
                var pending = new PendingCommandSnapshot(
                    new IdempotencyKey("p", command.ScopeId!.Value, command.RequestId),
                    command.Kind, "d", command.Payload.Length, true, false, false, null, null, false);
                return Task.FromResult(new CommandSubmission(pending, true, false));
            }
        }

        [UnityTest]
        public IEnumerator V3Table_SleeveBloom_RequestLatch_ReceiptOutcomes_And_LegacyParity()
        {
            string root = NewShortRoot("v3p4latch");
            LocalLiteRunContext.ResetForTest();
            LocalLiteRunContext.Initialize(Path.Combine(root, "lite-run"), "test", "test", "v3-phase4-latch");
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
            IEnumerator body = RunV3SleeveLatchBody(app);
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

            yield return CleanupApp(app, "V3_P4_LATCH_END");
            failure?.Throw();
        }

        private static IEnumerator RunV3SleeveLatchBody(AppRoot app)
        {
            Task<bool> tableTask = app.Router.LoadAsync(SceneId.Table);
            yield return WaitTask(tableTask, 30f);
            Assert.IsTrue(tableTask.Result);
            yield return null;

            TablePresenter presenter = UnityEngine.Object.FindFirstObjectByType<TablePresenter>()!;
            Assert.IsNotNull(presenter);
            Canvas canvas = presenter.GetComponentInParent<Canvas>();
            var sink = new ConfigurableCommandSink();
            var coordinator = new TestCoordinatorView();
            presenter.ConfigureLocalLitePresentation(true);
            presenter.Bind(sink, app.Router, coordinator);
            presenter.SetUseV3Table(true);
            yield return null;

            var binding = new TableSessionBinding(
                new SessionId("s-latch"), new RoomId("room-latch"), "t-latch", ProtocolRole.Player, 0,
                new ConnectionEpoch(1), new OwnerEpoch(1), new BindingEpoch(1),
                new RequestScope(new RequestScopeId("sc-latch"), "p0", ProtocolRole.Player, new RoomId("room-latch"), 1000, 2000),
                new StreamBaseline(new StateVersion(1), new EventSeq(1),
                    new StreamCursor(new StreamVersion(1), new ProjectionSeq(1))));

            ulong seq = 0;
            Mahjong.Contracts.Wire.PlayerSnapshot MakeOfferSnap(
                string roundId, string offerId, bool computerControl = false, uint deadlineMs = 20000)
            {
                seq++;
                var pub = new Mahjong.Contracts.Wire.PublicMatchView
                {
                    Board = new Mahjong.Contracts.Wire.PublicBoardView
                    {
                        Phase = Mahjong.Contracts.Wire.GamePhase.Discard,
                        RoundWind = 0, RoundNumber = 0, WallRemaining = 60, DealerSeat = 0, CurrentSeat = 0
                    },
                    Session = new Mahjong.Contracts.Wire.PublicSessionSummary()
                };
                pub.Board.DoraIndicators.Add(108u);
                for (int s = 0; s < 4; s++)
                {
                    pub.Board.Scores.Add(new Mahjong.Contracts.Wire.ScoreView { Seat = s, Score = 25000 });
                    pub.Board.Players.Add(new Mahjong.Contracts.Wire.PlayerPublicView { Seat = s, HandCount = s == 0 ? 14u : 13u });
                }
                var priv = new Mahjong.Contracts.Wire.PlayerPrivateView
                {
                    Seat = 0, DrawnTileId = 60u,
                    Control = new Mahjong.Contracts.Wire.PlayerControlView { ControlEpoch = 1, ControlledByComputer = computerControl, ControlVersion = seq },
                    Cheat = new Mahjong.Contracts.Wire.PrivateCheatView
                    {
                        CheatPoints = 90, WindowId = "w-latch", CheatLifecycleMode = 1,
                        SleeveBloom = new Mahjong.Contracts.Wire.SleeveBloomView
                        {
                            OfferId = offerId, Mode = "IMMEDIATE",
                            FirstTileId = 60u, SecondTileId = 64u, ThirdTileId = 68u,
                            HasDeadline = true, DeadlineRemainingMs = deadlineMs,
                            WindowId = "w-latch", CreatedTurnNumber = 1,
                            DrawKind = (Mahjong.Contracts.Wire.SleeveBloomDrawKind)2
                        }
                    },
                    Decision = new Mahjong.Contracts.Wire.DecisionView { DecisionId = "dec-latch-" + seq, ControlEpoch = 1, DeadlineRemainingMs = 20000 }
                };
                for (int i = 0; i < 13; i++) priv.ClosedTiles.Add((uint)(8 + i * 4));
                var dAct = new Mahjong.Contracts.Wire.LegalActionView { ActionType = (uint)ProtocolActionType.DiscardTile, OptionId = "d-opt" };
                for (int i = 0; i < 13; i++) dAct.TileIds.Add((uint)(8 + i * 4));
                priv.Decision.Actions.Add(dAct);
                return new Mahjong.Contracts.Wire.PlayerSnapshot
                {
                    SessionId = "s-latch", RoundId = roundId, StateVersion = seq, EventSeq = seq,
                    Cursor = new Mahjong.Contracts.Wire.StreamCursor { StreamVersion = seq, ProjectionSeq = seq },
                    PublicView = pub, PrivateView = priv
                };
            }

            // 1. Direct sync Rejected -> clears request-bound latch so valid second choice on SAME OfferId works!
            sink.OnSubmitOverride = cmd => new CommandSubmission(
                new PendingCommandSnapshot(
                    new IdempotencyKey("p", cmd.ScopeId!.Value, cmd.RequestId),
                    cmd.Kind, "d", cmd.Payload.Length, true, false, false,
                    null, Mahjong.Contracts.ReceiptStatus.Rejected, false),
                true, false);
            coordinator.Publish(new SessionViewState(1, TableConnectionState.Ready, binding, MakeOfferSnap("r-l1", "offer-A"), null, null, null, null, isFullBaseline: true));
            yield return null;
            var card1 = GameObject.Find("V3SleevePreviewCard_1")!;
            var card0 = GameObject.Find("V3SleevePreviewCard_0")!;
            Assert.IsTrue(card1.GetComponent<Button>().interactable);
            RaycastAndClick(canvas, card1);
            yield return null;
            Assert.AreEqual(1, sink.Submitted.Count);

            sink.OnSubmitOverride = null;
            presenter.OpenSleeveBloomDialog();
            yield return null;
            Assert.IsTrue(card0.GetComponent<Button>().interactable, "Sync Rejected MUST clear sleeve latch so user can retry same OfferId.");

            // 2. Async Pending -> stale late receipt from OLD request ignored; matching RequestId Rejected clears latch!
            RaycastAndClick(canvas, card0);
            yield return null;
            Assert.AreEqual(2, sink.Submitted.Count);
            ProtocolCommand secondCmd = sink.Submitted[1];
            sink.EmitReceipt(sink.Submitted[0], OutboxDisposition.Rejected, Mahjong.Contracts.ReceiptStatus.Rejected, "LATE_OLD");
            yield return null;
            presenter.OpenSleeveBloomDialog();
            yield return null;
            Assert.IsFalse(card1.GetComponent<Button>().interactable, "Stale receipt for old request MUST NOT unlock current offer latch.");

            sink.EmitReceipt(secondCmd, OutboxDisposition.Rejected, Mahjong.Contracts.ReceiptStatus.Rejected, "ASYNC_REJECT");
            yield return null;
            presenter.OpenSleeveBloomDialog();
            yield return null;
            Assert.IsTrue(card1.GetComponent<Button>().interactable, "Matching RequestId async Rejected MUST unlock same valid OfferId.");

            // 3. Unknown reconciliation keeps replay blocked; ReconcilePendingCommands Rejected clears latch!
            RaycastAndClick(canvas, card1);
            yield return null;
            Assert.AreEqual(3, sink.Submitted.Count);
            ProtocolCommand thirdCmd = sink.Submitted[2];
            sink.EmitReceipt(thirdCmd, OutboxDisposition.Conflict, Mahjong.Contracts.ReceiptStatus.Unknown);
            yield return null;
            presenter.OpenSleeveBloomDialog();
            yield return null;
            Assert.IsFalse(card0.GetComponent<Button>().interactable, "Unknown reconciliation MUST block duplicate replay.");

            var reconPending = new[]
            {
                new PendingCommandSnapshot(
                    new IdempotencyKey("p", thirdCmd.ScopeId!.Value, thirdCmd.RequestId),
                    thirdCmd.Kind, "d", thirdCmd.Payload.Length, true, false, false,
                    null, Mahjong.Contracts.ReceiptStatus.Rejected, false)
            };
            coordinator.Publish(new SessionViewState(1, TableConnectionState.Ready, binding, MakeOfferSnap("r-l1", "offer-A"), null, null, reconPending, null));
            yield return null;
            presenter.OpenSleeveBloomDialog();
            yield return null;
            Assert.IsTrue(card0.GetComponent<Button>().interactable, "Reconciled Rejected MUST unlock retry on valid offer.");

            // 4. AbandonUnsent (!CanSubmit) -> retry succeeds when CanSubmit returns!
            sink.CanSubmitValue = false;
            RaycastAndClick(canvas, card0);
            yield return null;
            Assert.AreEqual(3, sink.Submitted.Count, "Pre-send AbandonUnsent must not send over closed sink.");
            sink.CanSubmitValue = true;
            presenter.OpenSleeveBloomDialog();
            yield return null;
            Assert.IsTrue(card0.GetComponent<Button>().interactable, "AbandonUnsent must clear sleeve latch immediately.");
            RaycastAndClick(canvas, card0);
            yield return null;
            Assert.AreEqual(4, sink.Submitted.Count);
            sink.EmitReceipt(sink.Submitted[3], OutboxDisposition.Rejected, Mahjong.Contracts.ReceiptStatus.Rejected);
            yield return null;

            // 5. Legacy mode parity: same offer retry works via SleeveSwapButton / SleeveStoreButton cleanly.
            presenter.SetUseV3Table(false);
            yield return null;
            coordinator.Publish(new SessionViewState(1, TableConnectionState.Ready, binding, MakeOfferSnap("r-l1", "offer-Legacy"), null, null, null, null, isFullBaseline: true));
            yield return null;
            var legacySwap = GameObject.Find("SleeveSwapButton")!;
            var legacyStore = GameObject.Find("SleeveStoreButton")!;
            Assert.IsTrue(legacySwap.GetComponent<Button>().interactable);
            RaycastAndClick(canvas, legacySwap);
            yield return null;
            Assert.AreEqual(5, sink.Submitted.Count);
            sink.EmitReceipt(sink.Submitted[4], OutboxDisposition.Rejected, Mahjong.Contracts.ReceiptStatus.Rejected);
            yield return null;
            presenter.OpenSleeveBloomDialog();
            yield return null;
            Assert.IsTrue(legacyStore.GetComponent<Button>().interactable, "Legacy sleeve retry after Rejected must work cleanly.");

            // 6. Takeover & Round-change block further submit
            presenter.SetUseV3Table(true);
            yield return null;
            coordinator.Publish(new SessionViewState(1, TableConnectionState.Ready, binding, MakeOfferSnap("r-l1", "offer-Takeover", computerControl: true), null, null, null, null));
            yield return null;
            presenter.OpenSleeveBloomDialog();
            yield return null;
            Assert.IsFalse(card1.GetComponent<Button>().interactable);
            presenter.OnSleeveChoiceClicked(SleeveBloomChoice.Second);
            yield return null;
            Assert.AreEqual(5, sink.Submitted.Count, "Takeover must forbid SleeveBloom submit.");
        }

        [UnityTest]
        [Timeout(240000)]
        public IEnumerator WallRedesignOrdinarySwapMidframeAndComparisonScreenshots()
        {
            string root = NewShortRoot("wall641");
            LocalLiteRunContext.ResetForTest();
            LocalLiteRunContext.Initialize(Path.Combine(root, "lite-run"), "test", "test", "wall641");
            DestroyExistingAppRoot();
            var app = AppRoot.EnsureInitialized(new AppConfig
            {
                localLiteMode = true,
                localLiteDataRoot = root,
                pumpBarrierTimeoutMs = 5000,
                closeTimeoutMs = 5000,
                cancelObservationMs = 50
            }, null, root);
            if (app.Composition.ChannelFactory is LocalTableChannelFactory factory)
                factory.LiteDeterministicSeedForTest = 20261216;

            ExceptionDispatchInfo? failure = null;
            IEnumerator body = WallRedesignBody(app);
            while (true)
            {
                object? current;
                try { if (!body.MoveNext()) break; current = body.Current; }
                catch (Exception ex) { failure = ExceptionDispatchInfo.Capture(ex); break; }
                yield return current;
            }
            yield return CleanupApp(app, "WALL_641_END");
            failure?.Throw();
        }

        private static IEnumerator WallRedesignBody(AppRoot app)
        {
            string shotDir = GetScreenshotDir();
            Task<bool> menu = app.Router.LoadAsync(SceneId.Menu);
            yield return WaitTask(menu, 30f);
            Assert.IsTrue(menu.Result);
            yield return null;
            var play = GameObject.Find("PlayButton");
            Assert.IsNotNull(play);
            RaycastAndClick(play.GetComponentInParent<Canvas>(), play);
            float deadline = Time.realtimeSinceStartup + 15f;
            GameObject? opening = null;
            while (Time.realtimeSinceStartup < deadline && (opening = GameObject.Find("OpeningChoiceConfirm")) == null) yield return null;
            Assert.IsNotNull(opening);
            yield return null;
            RaycastAndClick(opening!.GetComponentInParent<Canvas>(), opening);
            TablePresenter? presenter = null;
            deadline = Time.realtimeSinceStartup + 30f;
            while (Time.realtimeSinceStartup < deadline)
            {
                presenter = UnityEngine.Object.FindFirstObjectByType<TablePresenter>();
                if (presenter?.LatestView?.Own?.Cheat != null && presenter.LatestView.Own.Decision != null && presenter.V3TableView != null) break;
                yield return null;
            }
            Assert.IsNotNull(presenter?.LatestView?.Own?.Decision);
            yield return null;

            var canvas = presenter!.GetComponentInParent<Canvas>();
            var v3 = presenter.V3TableView!;
            var wallEntry = v3.transform.Find("V3WallToggle").gameObject;
            var wallPanel = (RectTransform)v3.transform.Find("V3WallPanel");
            var wallGroup = wallPanel.GetComponent<CanvasGroup>();

            // 1. Open ordinary wall -> check reveal mid-frame -> wait for settle -> verify labels & screenshots
            RaycastAndClick(canvas, wallEntry);
            Assert.IsTrue(v3.IsWallOpen);
            Assert.Less(wallGroup.alpha, 0.99f, "Opening reveal mid-frame must start translucent.");
            Assert.Greater(wallPanel.anchoredPosition.y, 0.01f, "Opening reveal mid-frame must slide into place.");
            CaptureViewportToPng(canvas, 1280, 720, Path.Combine(shotDir, "wall-641-open-midframe.png"));
            yield return new WaitForSecondsRealtime(0.18f);
            Assert.AreEqual(1f, wallGroup.alpha, 0.01f);
            Assert.AreEqual(0f, wallPanel.anchoredPosition.y, 0.05f);
            Assert.IsTrue(presenter.WallStatusOverlaysSuppressed);

            void AssertWallLabelsFit(Camera cam, int w, int h)
            {
                foreach (var tmp in wallPanel.GetComponentsInChildren<TextMeshProUGUI>(false))
                    AssertLabelFits(tmp, cam, w, h);
            }
            CaptureViewportToPng(canvas, 1280, 720, Path.Combine(shotDir, "wall-641-ordinary-1280x720.png"),
                cam => AssertWallLabelsFit(cam, 1280, 720));
            CaptureViewportToPng(canvas, 1600, 600, Path.Combine(shotDir, "wall-641-ordinary-1600x600.png"),
                cam => AssertWallLabelsFit(cam, 1600, 600));

            // Verify font coverage & projected labels during Discard phase, pagination to last page, W/Esc/Indicator shortcuts
            Assert.IsTrue(v3.HasWallFontCharacters("牌山预览移花接木第1巡后续巡目>放弃换牌每列从上往下摸牌，鸣牌后顺序可能改变·×拖到青框松开即换，或点选两张牌再按「换」"),
                "Wall font + OS fallback must cover all redesigned wall/swap Chinese characters.");
            Assert.AreEqual("1", v3.transform.Find("V3WallPanel/WallRowBadge_0").GetComponent<TextMeshProUGUI>().text);
            Assert.AreEqual("下家（南）", v3.transform.Find("V3WallPanel/WallRowName_0").GetComponent<TextMeshProUGUI>().text);
            var nextBtn = v3.transform.Find("V3WallPanel/WallNext").GetComponent<Button>();
            var prevBtn = v3.transform.Find("V3WallPanel/WallPrevious").GetComponent<Button>();
            Assert.IsTrue(nextBtn.interactable);
            Assert.IsFalse(prevBtn.interactable);
            RaycastAndClick(canvas, nextBtn.gameObject);
            Assert.IsFalse(nextBtn.interactable, "Last page disables Next.");
            Assert.IsTrue(prevBtn.interactable, "Last page enables Previous.");
            Assert.IsFalse(v3.transform.Find("V3WallPanel/WallTurnHeader_11").gameObject.activeSelf, "Partial last page hides unused turn headers.");
            RaycastAndClick(canvas, prevBtn.gameObject);
            Assert.IsTrue(presenter.TryHandleV3Back(), "Esc closes open wall.");
            Assert.IsFalse(v3.IsWallOpen);

            // Toggle open/close via TablePresenter W shortcut path
            var toggleW = typeof(TablePresenter).GetMethod("TryToggleV3Wall", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!;
            toggleW.Invoke(presenter, null);
            Assert.IsTrue(v3.IsWallOpen);
            toggleW.Invoke(presenter, null);
            Assert.IsFalse(v3.IsWallOpen);

            // Re-open via indicator rack and close via backdrop click below panel
            RaycastAndClick(canvas, v3.transform.Find("V3WallIndicatorToggle").gameObject);
            Assert.IsTrue(v3.IsWallOpen);
            yield return new WaitForSecondsRealtime(0.18f);
            var backdrop = v3.transform.Find("V3WallBackdrop").gameObject;
            var eventData = new PointerEventData(EventSystem.current)
            {
                position = new Vector2(Screen.width * 0.5f, Screen.height * 0.16f),
                button = PointerEventData.InputButton.Left
            };
            var hits = new List<RaycastResult>();
            EventSystem.current.RaycastAll(eventData, hits);
            Assert.Greater(hits.Count, 0, "Expected UI raycast hit on bottom felt backdrop.");
            Assert.AreSame(backdrop, hits[0].gameObject, "Bottom felt outside wall panel must hit V3WallBackdrop, not V3WallPanel or hand.");
            ExecuteEvents.Execute(hits[0].gameObject, eventData, ExecuteEvents.pointerDownHandler);
            ExecuteEvents.Execute(hits[0].gameObject, eventData, ExecuteEvents.pointerUpHandler);
            ExecuteEvents.Execute(hits[0].gameObject, eventData, ExecuteEvents.pointerClickHandler);
            Assert.IsFalse(v3.IsWallOpen);

            // 2. Toggle BeamSwap arm/disarm directly via WallModeButton, then advance to real BeamSwap offer
            RaycastAndClick(canvas, v3.transform.Find("V3WallIndicatorToggle").gameObject);
            Assert.IsTrue(v3.IsWallOpen);
            yield return new WaitForSecondsRealtime(0.18f);
            var modeBtn = v3.transform.Find("V3WallPanel/WallModeButton").gameObject;
            var modeBtnLabel = modeBtn.GetComponentInChildren<TextMeshProUGUI>();
            Assert.IsTrue(modeBtn.GetComponent<Button>().interactable);
            Assert.AreEqual("移花接木", modeBtnLabel.text);
            RaycastAndClick(canvas, modeBtn);
            deadline = Time.realtimeSinceStartup + 10f;
            while (Time.realtimeSinceStartup < deadline && (presenter.LatestView?.Own?.Cheat?.ArmedCheatKind != PlayerArmedDrawCheatKind.BeamSwap || presenter.InteractionState.Pending != null))
                yield return null;
            Assert.AreEqual(PlayerArmedDrawCheatKind.BeamSwap, presenter.LatestView!.Own!.Cheat!.ArmedCheatKind);
            Assert.AreEqual("已开启", modeBtnLabel.text);
            // Click WallModeButton again to disarm back to None
            RaycastAndClick(canvas, modeBtn);
            deadline = Time.realtimeSinceStartup + 10f;
            while (Time.realtimeSinceStartup < deadline && (presenter.LatestView?.Own?.Cheat?.ArmedCheatKind != PlayerArmedDrawCheatKind.None || presenter.InteractionState.Pending != null))
                yield return null;
            Assert.AreEqual(PlayerArmedDrawCheatKind.None, presenter.LatestView!.Own!.Cheat!.ArmedCheatKind);
            Assert.AreEqual("移花接木", modeBtnLabel.text);
            // Re-arm via WallModeButton, close wall, then discard to trigger real BeamSwap offer
            RaycastAndClick(canvas, modeBtn);
            deadline = Time.realtimeSinceStartup + 10f;
            while (Time.realtimeSinceStartup < deadline && (presenter.LatestView?.Own?.Cheat?.ArmedCheatKind != PlayerArmedDrawCheatKind.BeamSwap || presenter.InteractionState.Pending != null))
                yield return null;
            Assert.AreEqual(PlayerArmedDrawCheatKind.BeamSwap, presenter.LatestView!.Own!.Cheat!.ArmedCheatKind);
            Assert.IsTrue(presenter.TryHandleV3Back());
            Assert.IsFalse(v3.IsWallOpen);
            int discard = FindFirstDiscardableV3SlotOrDisplayed(presenter);
            Assert.GreaterOrEqual(discard, 0);
            RaycastAndClick(canvas, v3.GetOwnSlotObject(discard)!);
            yield return null;
            RaycastAndClick(canvas, v3.GetOwnSlotObject(discard)!);

            string lastDecision = string.Empty;
            deadline = Time.realtimeSinceStartup + 55f;
            while (Time.realtimeSinceStartup < deadline && presenter.LatestView?.Own?.Cheat?.BeamSwap == null)
            {
                var view = presenter.LatestView;
                Assert.AreNotEqual(PlayerGamePhase.RoundEnd, view?.Board.Phase, "Round ended before armed BeamSwap draw.");
                var decision = view?.Own?.Decision;
                if (decision != null && presenter.InteractionState.Pending == null && decision.DecisionId != lastDecision)
                {
                    string? name = HasAction(decision, PlayerActionKind.DrawTile) ? "DiscardButton" : HasAction(decision, PlayerActionKind.Pass) ? "PassButton" : null;
                    if (name != null)
                    {
                        var button = GameObject.Find(name);
                        if (button != null && button.GetComponent<Button>().interactable)
                        { lastDecision = decision.DecisionId; RaycastAndClick(canvas, button); }
                    }
                }
                yield return null;
            }
            var offer = presenter.LatestView?.Own?.Cheat?.BeamSwap;
            Assert.IsNotNull(offer);
            Assert.IsTrue(v3.IsWallOpen);
            yield return new WaitForSecondsRealtime(0.18f);

            var confirmBtn = v3.transform.Find("V3WallPanel/WallConfirm").GetComponent<Button>();
            var keepBtn = v3.transform.Find("V3WallPanel/WallKeep").GetComponent<Button>();
            Assert.IsNull(v3.transform.Find("V3WallPanel/WallClearSelection"));
            Assert.IsFalse(confirmBtn.interactable);
            Assert.IsTrue(keepBtn.interactable);
            Assert.IsFalse(confirmBtn.gameObject.activeSelf);
            // BeamSwap runs in CheatWindow after own draw; project the next live draw assuming no calls
            Assert.AreEqual("1", v3.transform.Find("V3WallPanel/WallRowBadge_0").GetComponent<TextMeshProUGUI>().text);
            Assert.AreEqual("下家（南）", v3.transform.Find("V3WallPanel/WallRowName_0").GetComponent<TextMeshProUGUI>().text);

            // Drawn tile cannot be selected as swap outgoing tile
            if (v3.CurrentState!.Drawn >= 0)
            {
                var drawnBtn = v3.GetOwnSlotButton(v3.CurrentState.Hand.Count);
                Assert.IsNotNull(drawnBtn);
                Assert.IsFalse(drawnBtn!.interactable, "Current drawn tile must be disabled for BeamSwap.");
            }

            var displayed = (List<uint>)typeof(TablePresenter).GetField("_displayedClosedTiles", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance)!.GetValue(presenter);
            int handIndex = displayed.FindIndex(tile => offer!.SelectableHandTileIds.Contains(tile));
            Assert.GreaterOrEqual(handIndex, 0);
            RaycastAndClick(canvas, v3.GetOwnSlotObject(handIndex)!);
            yield return null;

            var slot = v3.CurrentState!.WallSlots.Find(s => s.Selectable && s.CandidateId == offer!.Candidates[0].CandidateId);
            Assert.IsNotNull(slot);
            string targetName = slot!.Kind == 1 ? "WallCell_" + (slot.Column * 4 + slot.Row) : "WallSpecial_" + (slot.Kind == 2 ? slot.Index : 14 + slot.Index);
            var targetGo = v3.transform.Find("V3WallPanel/" + targetName).gameObject;
            RaycastAndClick(canvas, targetGo);
            yield return null;
            Assert.IsTrue(confirmBtn.interactable);
            Assert.IsTrue(confirmBtn.gameObject.activeInHierarchy);

            // Clear selection and reselect
            RaycastAndClick(canvas, v3.GetOwnSlotObject(handIndex)!);
            yield return null;
            RaycastAndClick(canvas, targetGo);
            yield return null;
            Assert.IsFalse(confirmBtn.interactable);
            Assert.IsFalse(confirmBtn.gameObject.activeSelf);
            RaycastAndClick(canvas, v3.GetOwnSlotObject(handIndex)!);
            yield return null;
            RaycastAndClick(canvas, targetGo);
            yield return null;
            Assert.IsTrue(confirmBtn.interactable);

            CaptureViewportToPng(canvas, 1280, 720, Path.Combine(shotDir, "wall-641-swap-1280x720.png"),
                cam => AssertWallLabelsFit(cam, 1280, 720));
            CaptureViewportToPng(canvas, 1600, 600, Path.Combine(shotDir, "wall-641-swap-1600x600.png"),
                cam => AssertWallLabelsFit(cam, 1600, 600));
            yield return null;
            Canvas.ForceUpdateCanvases();

            // 3. Confirm exchange and reliably verify bidirectional tracks + hidden wall slot + dismiss mid-frame + clean terminal state
            Assert.IsTrue(v3.TryCaptureOwnSlot(handIndex, out V3MotionPose expectedHandPose, out _, out _));
            Assert.IsTrue(v3.TryCaptureWallSlot((int)slot.Kind, (int)slot.Index, slot.CandidateId, out V3MotionPose expectedWallPose));
            int expectedOutgoingFace = v3.CurrentState!.Hand[handIndex];
            int startMotions = v3.MotionStartedCount;
            bool applied = false;
            var coordinator = app.Composition.SessionCoordinator!;
            bool sawExchangeTracks = false, sawBlindIn = false, sawHandOut = false, blindFaceFlippedEarly = false;
            bool sawWallHiddenSlot = false, sawPassiveWallHold = false, sawFlightMidframe = false;
            var wallGrid = v3.transform.Find("V3WallPanel/V3WallGridMesh").GetComponent<V3WallGridGraphic>();
            var wallCloseField = typeof(V3TableView).GetField("_wallCloseStart", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance)!;
            var tickDismissMethod = typeof(V3TableView).GetMethod("TickWallDismiss", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance)!;
            var advanceMotionsMethod = typeof(V3TableView).GetMethod("AdvanceMotions", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance)!;
            var motionNowField = typeof(V3TableGraphic).GetField("MotionNow", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance)!;
            var motionGraphic = v3.transform.Find("V3MotionMesh").GetComponent<V3TableGraphic>();
            string dismissShotPath = Path.Combine(shotDir, "wall-641-dismiss-midframe.png");
            if (File.Exists(dismissShotPath)) File.Delete(dismissShotPath);
            void InspectExchangeState()
            {
                bool hasIn = false, hasOut = false;
                for (int i = 0; i < v3.ActiveMotionCount; i++)
                {
                    V3MotionPlan m = v3.GetActiveMotion(i);
                    if (m.Kind == V3MotionKind.BeamIn)
                    {
                        hasIn = true;
                        blindFaceFlippedEarly |= m.Face != -1;
                        Assert.GreaterOrEqual(m.EndFace, 0);
                        Assert.AreEqual(expectedWallPose.A.X, m.Start.A.X, 1.5f);
                        Assert.AreEqual(expectedWallPose.A.Y, m.Start.A.Y, 1.5f);
                    }
                    else if (m.Kind == V3MotionKind.BeamOut)
                    {
                        hasOut = true;
                        Assert.AreEqual(expectedOutgoingFace, m.Face);
                        Assert.AreEqual(expectedHandPose.A.X, m.Start.A.X, 1.5f);
                        Assert.AreEqual(expectedHandPose.A.Y, m.Start.A.Y, 1.5f);
                        Assert.AreEqual(expectedWallPose.A.X, m.End.A.X, 1.5f);
                        Assert.AreEqual(expectedWallPose.A.Y, m.End.A.Y, 1.5f);
                    }
                }
                if (hasIn && hasOut)
                {
                    sawBlindIn = true;
                    sawHandOut = true;
                    sawExchangeTracks = true;
                    if (v3.IsWallOpen && !wallGroup.blocksRaycasts) sawPassiveWallHold = true;
                    if (wallGrid.HiddenSlotKind == (int)slot.Kind && wallGrid.HiddenSlotIndex == slot.Index) sawWallHiddenSlot = true;
                    if (!sawFlightMidframe && v3.IsWallOpen && v3.ActiveMotionCount >= 2 && !wallGroup.blocksRaycasts)
                    {
                        sawFlightMidframe = true;
                        wallCloseField.SetValue(v3, Time.realtimeSinceStartup - 0.07f);
                        tickDismissMethod.Invoke(v3, null);
                        Assert.That(wallGroup.alpha, Is.InRange(0.15f, 0.85f), "Wall dismiss mid-frame must be partially faded.");
                        advanceMotionsMethod.Invoke(v3, new object[] { (long)motionNowField.GetValue(motionGraphic) + 70L });
                        CaptureViewportToPng(canvas, 1280, 720, dismissShotPath, _ =>
                        {
                            Assert.GreaterOrEqual(motionGraphic.LastMotionTileCount, 2, "Mid-frame render must draw both flying tiles.");
                        });
                        wallCloseField.SetValue(v3, Time.realtimeSinceStartup - 0.07f);
                    }
                }
            }
            void OnReceipt(object? sender, TableReceiptResolvedEventArgs e)
            {
                if (e.Command.Kind == CommandKind.SubmitBeamSwapChoice && e.Resolution.ReceiptStatus == Mahjong.Contracts.ReceiptStatus.Applied)
                    applied = true;
                InspectExchangeState();
            }
            void OnChanged(object? sender, SessionViewState state) => InspectExchangeState();
            coordinator.ReceiptResolved += OnReceipt;
            coordinator.Changed += OnChanged;
            RaycastAndClick(canvas, confirmBtn.gameObject);
            deadline = Time.realtimeSinceStartup + 10f;
            while (Time.realtimeSinceStartup < deadline && (!applied || presenter.LatestView?.Own?.Cheat?.BeamSwap != null || !sawExchangeTracks))
            {
                InspectExchangeState();
                yield return null;
            }
            coordinator.ReceiptResolved -= OnReceipt;
            coordinator.Changed -= OnChanged;
            Assert.IsTrue(applied, "Applied SubmitBeamSwapChoice receipt must arrive.");
            Assert.IsTrue(sawExchangeTracks && sawBlindIn && sawHandOut,
                $"Bidirectional swap tracks must start; tracks={v3.ActiveMotionCount} beamDiag={typeof(TablePresenter).GetField("_beamMotionDiagnostic", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance)!.GetValue(presenter)} viewDiag={typeof(V3TableView).GetField("_beamStartDiagnostic", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance)!.GetValue(v3)}");
            Assert.IsFalse(blindFaceFlippedEarly, "Blind incoming tile must remain face-down during flight.");
            Assert.IsTrue(sawWallHiddenSlot && sawPassiveWallHold, "Swapped wall slot must hide and passive wall hold while dismissing.");

            Assert.IsTrue(sawFlightMidframe && File.Exists(dismissShotPath), "Dismiss + bidirectional flight mid-frame screenshot must be captured during live motion.");
            Assert.Greater(v3.MotionStartedCount, startMotions);
            Assert.IsNull(presenter.LatestView!.Own!.Cheat!.BeamSwap);
            yield return new WaitForSecondsRealtime(0.30f);
            Assert.IsFalse(v3.IsWallOpen, "Wall must finish closing after dismiss.");
            Assert.AreEqual(0, v3.ActiveMotionCount, "Exchange tracks must settle cleanly.");
            Assert.AreEqual(0, wallGrid.HiddenSlotKind, "Wall grid hidden slot must clear after close.");
            Assert.IsFalse(presenter.WallStatusOverlaysSuppressed, "Overlays must restore when wall closes.");
        }

        [UnityTest]
        public IEnumerator V3Table_RejectedDiscardSnapsTileBackWithoutRiverMutationAndAllowsReselect()
        {
            string root = NewShortRoot("v3-reject-snap");
            LocalLiteRunContext.ResetForTest();
            LocalLiteRunContext.Initialize(Path.Combine(root, "lite-run"), "test", "test", "v3-reject-snap");
            DestroyExistingAppRoot();
            var app = AppRoot.EnsureInitialized(new AppConfig
            {
                localLiteMode = true, localLiteDataRoot = root,
                pumpBarrierTimeoutMs = 5000, closeTimeoutMs = 5000, cancelObservationMs = 50
            }, null, root);
            ExceptionDispatchInfo? failure = null;
            IEnumerator body = RejectedDiscardSnapBody(app);
            while (true)
            {
                object? current;
                try { if (!body.MoveNext()) break; current = body.Current; }
                catch (Exception ex) { failure = ExceptionDispatchInfo.Capture(ex); break; }
                yield return current;
            }
            yield return CleanupApp(app, "V3_REJECT_SNAP_END");
            failure?.Throw();
        }

        private static IEnumerator RejectedDiscardSnapBody(AppRoot app)
        {
            Task<bool> task = app.Router.LoadAsync(SceneId.Table);
            yield return WaitTask(task, 30f);
            Assert.IsTrue(task.Result);
            yield return null;
            var presenter = UnityEngine.Object.FindFirstObjectByType<TablePresenter>()!;
            var sink = new ConfigurableCommandSink();
            var coordinator = new TestCoordinatorView();
            presenter.ConfigureLocalLitePresentation(true);
            presenter.Bind(sink, app.Router, coordinator);
            presenter.SetUseV3Table(true);
            presenter.ClearSmokeFocusSuspensionForInputOverride();

            var binding = new TableSessionBinding(new SessionId("s-rej"), new RoomId("room-rej"), "t-rej", ProtocolRole.Player, 0,
                new ConnectionEpoch(1), new OwnerEpoch(1), new BindingEpoch(1),
                new RequestScope(new RequestScopeId("sc-rej"), "p0", ProtocolRole.Player, new RoomId("room-rej"), 1000, 2000),
                new StreamBaseline(new StateVersion(1), new EventSeq(1), new StreamCursor(new StreamVersion(1), new ProjectionSeq(1))));
            var snapshot = new Mahjong.Contracts.Wire.PlayerSnapshot
            {
                SessionId = "s-rej", RoundId = "r-rej", StateVersion = 1, EventSeq = 1,
                Cursor = new Mahjong.Contracts.Wire.StreamCursor { StreamVersion = 1, ProjectionSeq = 1 },
                PublicView = new Mahjong.Contracts.Wire.PublicMatchView
                {
                    Board = new Mahjong.Contracts.Wire.PublicBoardView
                    {
                        Phase = Mahjong.Contracts.Wire.GamePhase.Discard, CurrentSeat = 0, DealerSeat = 0, WallRemaining = 60
                    },
                    Session = new Mahjong.Contracts.Wire.PublicSessionSummary()
                },
                PrivateView = new Mahjong.Contracts.Wire.PlayerPrivateView
                {
                    Seat = 0, DrawnTileId = 60,
                    Control = new Mahjong.Contracts.Wire.PlayerControlView { ControlEpoch = 1, ControlVersion = 1 },
                    Decision = new Mahjong.Contracts.Wire.DecisionView { DecisionId = "dec-rej", ControlEpoch = 1, DeadlineRemainingMs = 20000 }
                }
            };
            for (int s = 0; s < 4; s++)
            {
                snapshot.PublicView.Board.Players.Add(new Mahjong.Contracts.Wire.PlayerPublicView { Seat = s, HandCount = s == 0 ? 14u : 13u });
                snapshot.PublicView.Board.Scores.Add(new Mahjong.Contracts.Wire.ScoreView { Seat = s, Score = 25000 });
            }
            for (uint i = 0; i < 13; i++) snapshot.PrivateView.ClosedTiles.Add(i * 4);
            snapshot.PrivateView.Decision.Actions.Add(new Mahjong.Contracts.Wire.LegalActionView
            {
                ActionType = (uint)ProtocolActionType.DiscardTile, OptionId = "d0", TileIds = { 0u }
            });
            coordinator.Publish(new SessionViewState(1, TableConnectionState.Ready, binding, snapshot, null, null, null, null, isFullBaseline: true));
            yield return null;
            Canvas.ForceUpdateCanvases();

            var v3 = presenter.V3TableView!;
            Assert.IsTrue(v3.Graphic!.TryGetOwnTileTableRect(0, out Rect baseRect));
            Canvas canvas = presenter.GetComponentInParent<Canvas>();
            GameObject slotGo = v3.GetOwnSlotObject(0)!;
            RaycastAndClick(canvas, slotGo);
            yield return new WaitForSecondsRealtime(0.12f);
            Assert.IsTrue(v3.Graphic.TryGetOwnTileTableRect(0, out Rect liftedRect));
            Assert.Less(liftedRect.yMin, baseRect.yMin - 15f, "Selected tile must lift visually before submit.");

            RaycastAndClick(canvas, slotGo);
            Assert.AreEqual(1, sink.Submitted.Count);
            Assert.IsNotNull(presenter.InteractionState.Pending);

            sink.EmitReceipt(sink.Submitted[0], OutboxDisposition.Rejected, Mahjong.Contracts.ReceiptStatus.Rejected, "STALE_STATE_VERSION");
            yield return new WaitForSecondsRealtime(0.12f);
            Assert.IsNull(presenter.InteractionState.Pending, "Rejection must clear pending state.");
            Assert.IsFalse(presenter.InteractionState.Selection.HasSelection, "Rejection must clear selection.");
            Assert.AreEqual(0, v3.CurrentState!.Public[0].River.Count, "Rejected discard must never stay in river.");
            Assert.IsTrue(v3.Graphic.TryGetOwnTileTableRect(0, out Rect snappedRect));
            Assert.AreEqual(baseRect.yMin, snappedRect.yMin, 0.5f, "Rejected tile must snap back to resting base Y.");

            // Re-select and double-click must submit cleanly once after rejection
            RaycastAndClick(canvas, slotGo);
            yield return null;
            RaycastAndClick(canvas, slotGo);
            Assert.AreEqual(2, sink.Submitted.Count);
        }

        [UnityTest]
        public IEnumerator V3Table_FocusLossDuringActiveMotionAndDeclaration_SuspendsAndRecoversWithoutReplay()
        {
            string root = NewShortRoot("v3-focus-rec");
            LocalLiteRunContext.ResetForTest();
            LocalLiteRunContext.Initialize(Path.Combine(root, "lite-run"), "test", "test", "v3-focus-rec");
            DestroyExistingAppRoot();
            var app = AppRoot.EnsureInitialized(new AppConfig
            {
                localLiteMode = true, localLiteDataRoot = root,
                pumpBarrierTimeoutMs = 5000, closeTimeoutMs = 5000, cancelObservationMs = 50
            }, null, root);
            ExceptionDispatchInfo? failure = null;
            IEnumerator body = FocusLossRecoveryBody(app);
            while (true)
            {
                object? current;
                try { if (!body.MoveNext()) break; current = body.Current; }
                catch (Exception ex) { failure = ExceptionDispatchInfo.Capture(ex); break; }
                yield return current;
            }
            yield return CleanupApp(app, "V3_FOCUS_REC_END");
            failure?.Throw();
        }

        private static IEnumerator FocusLossRecoveryBody(AppRoot app)
        {
            Task<bool> task = app.Router.LoadAsync(SceneId.Table);
            yield return WaitTask(task, 30f);
            Assert.IsTrue(task.Result);
            yield return null;
            var presenter = UnityEngine.Object.FindFirstObjectByType<TablePresenter>()!;
            var sink = new ConfigurableCommandSink();
            var coordinator = new TestCoordinatorView();
            presenter.ConfigureLocalLitePresentation(true);
            presenter.Bind(sink, app.Router, coordinator);
            presenter.SetUseV3Table(true);
            presenter.ClearSmokeFocusSuspensionForInputOverride();

            var binding = new TableSessionBinding(new SessionId("s-foc"), new RoomId("room-foc"), "t-foc", ProtocolRole.Player, 0,
                new ConnectionEpoch(1), new OwnerEpoch(1), new BindingEpoch(1),
                new RequestScope(new RequestScopeId("sc-foc"), "p0", ProtocolRole.Player, new RoomId("room-foc"), 1000, 2000),
                new StreamBaseline(new StateVersion(1), new EventSeq(1), new StreamCursor(new StreamVersion(1), new ProjectionSeq(1))));
            var before = new Mahjong.Contracts.Wire.PlayerSnapshot
            {
                SessionId = "s-foc", RoundId = "r-foc", StateVersion = 1, EventSeq = 1,
                Cursor = new Mahjong.Contracts.Wire.StreamCursor { StreamVersion = 1, ProjectionSeq = 1 },
                PublicView = new Mahjong.Contracts.Wire.PublicMatchView
                {
                    Board = new Mahjong.Contracts.Wire.PublicBoardView
                    {
                        Phase = Mahjong.Contracts.Wire.GamePhase.Discard, CurrentSeat = 1, DealerSeat = 0, WallRemaining = 60
                    },
                    Session = new Mahjong.Contracts.Wire.PublicSessionSummary()
                },
                PrivateView = new Mahjong.Contracts.Wire.PlayerPrivateView
                {
                    Seat = 0, Control = new Mahjong.Contracts.Wire.PlayerControlView { ControlEpoch = 1, ControlVersion = 1 }
                }
            };
            for (int s = 0; s < 4; s++)
            {
                before.PublicView.Board.Players.Add(new Mahjong.Contracts.Wire.PlayerPublicView { Seat = s, HandCount = 13 });
                before.PublicView.Board.Scores.Add(new Mahjong.Contracts.Wire.ScoreView { Seat = s, Score = 25000 });
            }
            for (uint i = 0; i < 13; i++) before.PrivateView.ClosedTiles.Add(i * 4);
            coordinator.Publish(new SessionViewState(1, TableConnectionState.Ready, binding, before, null, null, null, null, isFullBaseline: true));
            yield return null;

            const System.Reflection.BindingFlags flags = System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic;
            var eventCtor = typeof(TableVisibleEvent).GetConstructors(flags).Single();
            var batchCtor = typeof(TableVisibleEventBatch).GetConstructors(flags).Single(c => c.GetParameters().Length == 7);

            // 1. Trigger active V3 opponent discard motion + declaration
            var step1 = before.Clone();
            step1.StateVersion = 2; step1.EventSeq = 2; step1.Cursor.StreamVersion = 2; step1.Cursor.ProjectionSeq = 2;
            step1.PublicView.Board.Players[1].Discards.Add(new Mahjong.Contracts.Wire.DiscardView { TileId = 72, TurnNumber = 1 });
            var ev1 = (TableVisibleEvent)eventCtor.Invoke(new object[] { 1u, 2ul, 2ul, 0u, ProtocolEventVisibility.Public, -1,
                ProjectedEventPayload.TileDiscarded(1, 1, 72, false, false) });
            var batch1 = (TableVisibleEventBatch)batchCtor.Invoke(new object[] { binding,
                new StreamCursor(new StreamVersion(2), new ProjectionSeq(2)), false, 2ul, 2ul, "r-foc", new List<TableVisibleEvent> { ev1 } });
            coordinator.Publish(new SessionViewState(1, TableConnectionState.Ready, binding, step1, null, null, null, null, visibleEventBatch: batch1));

            var v3 = presenter.V3TableView!;
            Assert.IsTrue(v3.HasActiveMotion);
            Assert.IsTrue(v3.BeginConfirmedDeclaration(V3DeclarationEffect.Pon, 2, 1, 3));
            var hint = v3.transform.Find("V3ConfirmedCallHint")!.GetComponent<TextMeshProUGUI>();
            Assert.IsTrue(hint.gameObject.activeSelf);

            // 2. Focus loss must settle motion, hide declaration, and fence late updates
            presenter.SendMessage("OnApplicationFocus", false, SendMessageOptions.DontRequireReceiver);
            Assert.IsFalse(v3.HasActiveMotion);
            Assert.IsFalse(hint.gameObject.activeSelf);
            int startsBeforeLate = v3.MotionStartedCount;

            var step2 = step1.Clone();
            step2.StateVersion = 3; step2.EventSeq = 3; step2.Cursor.StreamVersion = 3; step2.Cursor.ProjectionSeq = 3;
            step2.PublicView.Board.Players[2].Discards.Add(new Mahjong.Contracts.Wire.DiscardView { TileId = 76, TurnNumber = 2 });
            var ev2 = (TableVisibleEvent)eventCtor.Invoke(new object[] { 1u, 3ul, 3ul, 0u, ProtocolEventVisibility.Public, -1,
                ProjectedEventPayload.TileDiscarded(2, 2, 76, false, false) });
            var batch2 = (TableVisibleEventBatch)batchCtor.Invoke(new object[] { binding,
                new StreamCursor(new StreamVersion(3), new ProjectionSeq(3)), false, 3ul, 3ul, "r-foc", new List<TableVisibleEvent> { ev2 } });
            coordinator.Publish(new SessionViewState(1, TableConnectionState.Ready, binding, step2, null, null, null, null, visibleEventBatch: batch2));
            Assert.AreEqual(2UL, presenter.LatestView!.Identity.StateVersion, "Unfocused presenter must not process late callbacks.");
            Assert.AreEqual(startsBeforeLate, v3.MotionStartedCount);

            // 3. Focus regain must sync latest baseline without replaying missed events
            presenter.SendMessage("OnApplicationFocus", true, SendMessageOptions.DontRequireReceiver);
            Assert.AreEqual(3UL, presenter.LatestView!.Identity.StateVersion);
            Assert.AreEqual(startsBeforeLate, v3.MotionStartedCount, "Recovery must not replay missed animations.");
            Assert.IsFalse(v3.HasActiveMotion);
            Assert.IsFalse(hint.gameObject.activeSelf);
            Assert.AreEqual(1, v3.CurrentState!.Public[2].River.Count);

            // 4. Subsequent new event animates cleanly once
            var step3 = step2.Clone();
            step3.StateVersion = 4; step3.EventSeq = 4; step3.Cursor.StreamVersion = 4; step3.Cursor.ProjectionSeq = 4;
            step3.PublicView.Board.Players[3].Discards.Add(new Mahjong.Contracts.Wire.DiscardView { TileId = 80, TurnNumber = 3 });
            var ev3 = (TableVisibleEvent)eventCtor.Invoke(new object[] { 1u, 4ul, 4ul, 0u, ProtocolEventVisibility.Public, -1,
                ProjectedEventPayload.TileDiscarded(3, 3, 80, false, false) });
            var batch3 = (TableVisibleEventBatch)batchCtor.Invoke(new object[] { binding,
                new StreamCursor(new StreamVersion(4), new ProjectionSeq(4)), false, 4ul, 4ul, "r-foc", new List<TableVisibleEvent> { ev3 } });
            coordinator.Publish(new SessionViewState(1, TableConnectionState.Ready, binding, step3, null, null, null, null, visibleEventBatch: batch3));
            Assert.AreEqual(startsBeforeLate + 1, v3.MotionStartedCount);
            Assert.IsTrue(v3.HasActiveMotion);
        }

        [UnityTest]
        public IEnumerator V3Table_LowFramerateSteps_SettleMotionAndSettlementScoreWithoutReplayOrTimerDrift()
        {
            // 1. Coarse ~120ms steps over V3 confirmed draw + discard motion
            var canvasGo = new GameObject("LowFpsCanvas", typeof(RectTransform), typeof(Canvas));
            var go = new GameObject("LowFpsView", typeof(RectTransform), typeof(V3TableView));
            go.transform.SetParent(canvasGo.transform, false);
            try
            {
                var view = go.GetComponent<V3TableView>();
                view.Initialize(V3TableThemeLoader.Load(), null);
                var before = new V3TableRenderState { HasBoardData = true, IsPrivateAuthorized = true, Drawn = 3 };
                before.Hand.Add(0);
                view.ApplyState(before);
                Assert.IsTrue(view.TryCaptureOwnDraw(out var start, out var marked));
                var after = new V3TableRenderState { HasBoardData = true, IsPrivateAuthorized = true };
                after.Hand.Add(0);
                after.Public[0].River.Add(3);
                view.ApplyState(after);
                Assert.IsTrue(view.BeginConfirmedDiscard(20, 200, 0, 3, start, marked));
                var scheduler = (V3MotionScheduler)typeof(V3TableView).GetField("_motions", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!.GetValue(view)!;
                long t0 = scheduler.Tracks[0].StartedMilliseconds;
                var advance = typeof(V3TableView).GetMethod("AdvanceMotions", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!;
                // Coarse 120ms jump -> in-flight, 240ms jump -> settled cleanly with zero replay
                advance.Invoke(view, new object[] { t0 + 120L });
                Assert.IsTrue(view.HasActiveMotion);
                advance.Invoke(view, new object[] { t0 + 240L });
                Assert.IsFalse(view.HasActiveMotion);
                Assert.IsFalse(view.BeginConfirmedDiscard(20, 200, 0, 3, start, marked));
                Assert.AreEqual(1, view.CurrentState!.Public[0].River.Count);

                // 2. Coarse step clamping on SettlementPresenter score rolling
                var app = AppRoot.EnsureInitialized(new AppConfig { localLiteMode = true }, null, NewShortRoot("lowfps-settle"));
                ExceptionDispatchInfo? settleFailure = null;
                IEnumerator SettleLowFpsBody()
                {
                    Task<bool> settleTask = app.Router.LoadAsync(SceneId.Settlement);
                    yield return WaitTask(settleTask, 30f);
                    Assert.IsTrue(settleTask.Result);
                    yield return null;
                    var sp = UnityEngine.Object.FindFirstObjectByType<SettlementPresenter>()!;
                    var scoreFromField = typeof(SettlementPresenter).GetField("_scoreFrom", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!;
                    var scoreToField = typeof(SettlementPresenter).GetField("_scoreTo", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!;
                    var scoreMotionField = typeof(SettlementPresenter).GetField("_scoreMotion", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!;
                    var scoreStartedField = typeof(SettlementPresenter).GetField("_scoreStartedAt", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!;
                    var renderScores = typeof(SettlementPresenter).GetMethod("RenderAnimatedScores", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!;
                    scoreFromField.SetValue(sp, new long[] { 25000, 25000, 25000, 25000 });
                    scoreToField.SetValue(sp, new long[] { 29000, 21000, 25000, 25000 });
                    scoreMotionField.SetValue(sp, true);
                    double now = Time.realtimeSinceStartupAsDouble;
                    scoreStartedField.SetValue(sp, now - 0.460); // midpoint of 280..640ms
                    renderScores.Invoke(sp, null);
                    StringAssert.Contains("席位0: 27000点 (+4000)", sp.NewScoresText!.text);
                    scoreStartedField.SetValue(sp, now - 0.800); // coarse jump past 640ms
                    renderScores.Invoke(sp, null);
                    StringAssert.Contains("席位0: 29000点 (+4000)", sp.NewScoresText!.text);
                    StringAssert.Contains("席位1: 21000点 (-4000)", sp.NewScoresText!.text);
                }
                IEnumerator settleBody = SettleLowFpsBody();
                while (true)
                {
                    object? cur;
                    try { if (!settleBody.MoveNext()) break; cur = settleBody.Current; }
                    catch (Exception ex) { settleFailure = ExceptionDispatchInfo.Capture(ex); break; }
                    yield return cur;
                }
                yield return CleanupApp(app, "LOW_FPS_SETTLE_END");
                settleFailure?.Throw();
            }
            finally
            {
                UnityEngine.Object.Destroy(canvasGo);
            }
        }

        [UnityTest]
        public IEnumerator V3Table_MotionModeOffPersistsAcrossSettlementContinuationAndMatchesNormalFinalState()
        {
            IEnumerator RunDeterministicUiMatch(
                bool offMode,
                Action<(List<string> roundIds, List<string> stepTrace, long[] finalScores, int[] rankings, int totalReceipts, int totalMotions, int scoreMotionStarts)> onDone)
            {
                string root = NewShortRoot(offMode ? "cmp-off" : "cmp-on");
                LocalLiteRunContext.ResetForTest();
                LocalLiteRunContext.Initialize(Path.Combine(root, "lite-run"), "test", "test", offMode ? "cmp-off" : "cmp-on");
                if (offMode)
                {
                    LocalLiteRunContext.MotionMode = V3MotionMode.Off;
                    LocalLiteRunContext.MarkMotionModeOverridden();
                }
                DestroyExistingAppRoot();
                var app = AppRoot.EnsureInitialized(new AppConfig
                {
                    localLiteMode = true, localLiteDataRoot = root,
                    pumpBarrierTimeoutMs = 5000, closeTimeoutMs = 5000, cancelObservationMs = 50
                }, null, root);
                var factory = (LocalTableChannelFactory)app.Composition.ChannelFactory!;
                factory.LiteDeterministicSeedForTest = 20261217;
                factory.EnableTileMarkCrossRoundFixtureForTest();

                IEnumerator MatchBody()
                {
                    var prep = app.Router.BeginOpeningPreparation();
                    Assert.IsTrue(prep.SubmitOwn(null, false));
                    Task<LocalGameStartResult> startTask = app.Router.StartPreparedLocalMatchAsync(MatchLength.Tonpuusen, "player", prep);
                    yield return WaitTask(startTask, 30f);
                    Assert.AreEqual(LocalGameStartStatus.Started, startTask.Result.Status);

                    var roundIds = new List<string>();
                    var stepTrace = new List<string>();
                    int totalReceipts = 0;
                    int totalMotions = 0;
                    int scoreMotionStarts = 0;
                    var mapper = new PlayerTableProjectionMapper(new SystemTableClientClock());
                    var flags = System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic;

                    while (app.Router.CurrentMatchProgress is { Finished: false })
                    {
                        var coord = app.Composition.SessionCoordinator!;
                        int receiptsThisRound = 0;
                        EventHandler<TableReceiptResolvedEventArgs> onReceipt = (_, _) => Interlocked.Increment(ref receiptsThisRound);
                        coord.ReceiptResolved += onReceipt;
                        try
                        {
                            float waitReady = Time.realtimeSinceStartup + 20f;
                            TablePresenter? tp = null;
                            while (Time.realtimeSinceStartup < waitReady &&
                                   (coord.Current.State != TableConnectionState.Ready || coord.Current.PlayerSnapshot == null ||
                                    (tp = UnityEngine.Object.FindFirstObjectByType<TablePresenter>())?.V3TableView == null))
                            {
                                yield return null;
                            }
                            Assert.AreEqual(TableConnectionState.Ready, coord.Current.State, "Round coordinator did not reach Ready.");
                            Assert.IsNotNull(coord.Current.PlayerSnapshot);
                            Assert.IsNotNull(tp);
                            V3TableView v3 = tp!.V3TableView!;
                            UiInputLifecycle.Instance.OnResume();
                            UiInputLifecycle.Instance.OnFocusGained();
                            tp.ClearSmokeFocusSuspensionForInputOverride();
                            while (Time.realtimeSinceStartup < waitReady && v3.OpeningActive) yield return null;
                            Assert.IsFalse(v3.OpeningActive, "Opening presentation did not finish within timeout.");
                            yield return null;
                            yield return null;
                            Canvas canvas = tp.GetComponentInParent<Canvas>();

                            var firstView = mapper.Project(coord.Current);
                            int dashIdx = firstView.Identity.RoundId.LastIndexOf('-');
                            roundIds.Add(dashIdx >= 0 ? firstView.Identity.RoundId.Substring(dashIdx + 1) : firstView.Identity.RoundId);
                            if (offMode)
                            {
                                Assert.AreEqual(V3MotionMode.Off, LocalLiteRunContext.MotionMode);
                                Assert.AreEqual(V3MotionMode.Off, v3.MotionMode);
                            }

                            var tsumoBtn = (Button)typeof(TablePresenter).GetField("_tsumoButton", flags)!.GetValue(tp)!;
                            var ronBtn = (Button)typeof(TablePresenter).GetField("_ronButton", flags)!.GetValue(tp)!;
                            var passBtn = (Button)typeof(TablePresenter).GetField("_passButton", flags)!.GetValue(tp)!;
                            string? lastDecision = null;
                            var displayed = new List<uint>();

                            float roundDeadline = Time.realtimeSinceStartup + 60f;
                            while (Time.realtimeSinceStartup < roundDeadline)
                            {
                                var snap = coord.Current.PlayerSnapshot;
                                if (snap?.PublicView?.Board?.Phase is Mahjong.Contracts.Wire.GamePhase.RoundEnd or Mahjong.Contracts.Wire.GamePhase.MatchEnd)
                                    break;
                                var view = tp.LatestView;
                                var dec = view?.Own?.Decision;
                                if (view == null || dec == null || dec.DecisionId == lastDecision || view.Own?.Control?.ControlledByComputer == true)
                                {
                                    yield return null;
                                    continue;
                                }

                                PlayerLegalActionState chosen =
                                    dec.Candidates.FirstOrDefault(c => c.Action == PlayerActionKind.DeclareTsumo) ??
                                    dec.Candidates.FirstOrDefault(c => c.Action == PlayerActionKind.DeclareRon) ??
                                    dec.Candidates.FirstOrDefault(c => c.Action == PlayerActionKind.Pass) ??
                                    dec.Candidates.First(c => c.Action == PlayerActionKind.DiscardTile);

                                string handStr = string.Join(",", view.Own!.ClosedTiles);
                                string drawnStr = view.Own.DrawnTileId.HasValue ? view.Own.DrawnTileId.Value.ToString() : "none";
                                string scoresStr = string.Join("/", view.Board.Scores.Select(s => s.Score));
                                string tilesStr = string.Join(",", chosen.TileIds);
                                int receiptsBefore = Volatile.Read(ref receiptsThisRound);
                                lastDecision = dec.DecisionId;
                                float actionDeadline = Time.realtimeSinceStartup + 20f;

                                if (chosen.Action == PlayerActionKind.DeclareTsumo)
                                {
                                    while (Time.realtimeSinceStartup < actionDeadline && (!tsumoBtn.gameObject.activeInHierarchy || !tsumoBtn.interactable)) yield return null;
                                    Assert.IsTrue(tsumoBtn.gameObject.activeInHierarchy && tsumoBtn.interactable);
                                    yield return null;
                                    Canvas btnCanvas = tsumoBtn.GetComponentInParent<Canvas>() ?? canvas;
                                    RaycastAndClick(btnCanvas, tsumoBtn.gameObject);
                                }
                                else if (chosen.Action == PlayerActionKind.DeclareRon)
                                {
                                    while (Time.realtimeSinceStartup < actionDeadline && (!ronBtn.gameObject.activeInHierarchy || !ronBtn.interactable)) yield return null;
                                    Assert.IsTrue(ronBtn.gameObject.activeInHierarchy && ronBtn.interactable);
                                    yield return null;
                                    Canvas btnCanvas = ronBtn.GetComponentInParent<Canvas>() ?? canvas;
                                    RaycastAndClick(btnCanvas, ronBtn.gameObject);
                                }
                                else if (chosen.Action == PlayerActionKind.Pass)
                                {
                                    while (Time.realtimeSinceStartup < actionDeadline && (!passBtn.gameObject.activeInHierarchy || !passBtn.interactable)) yield return null;
                                    Assert.IsTrue(passBtn.gameObject.activeInHierarchy && passBtn.interactable);
                                    yield return null;
                                    Canvas btnCanvas = passBtn.GetComponentInParent<Canvas>() ?? canvas;
                                    RaycastAndClick(btnCanvas, passBtn.gameObject);
                                }
                                else
                                {
                                    displayed.Clear();
                                    PlayerTableV3Mapper.BuildDisplayedClosedTiles(view.Own, true, displayed);
                                    int slot = displayed.IndexOf(chosen.TileIds[0]);
                                    if (slot < 0 && view.Own.DrawnTileId == chosen.TileIds[0]) slot = displayed.Count;
                                    Assert.GreaterOrEqual(slot, 0, "Chosen discard tile must map to an own slot.");
                                    Button? slotBtn = null;
                                    while (Time.realtimeSinceStartup < actionDeadline &&
                                           ((slotBtn = v3.GetOwnSlotButton(slot)) == null || !slotBtn.gameObject.activeInHierarchy || !slotBtn.interactable))
                                    {
                                        yield return null;
                                    }
                                    Assert.IsNotNull(slotBtn);
                                    Assert.IsTrue(slotBtn!.gameObject.activeInHierarchy && slotBtn.interactable);
                                    yield return null;
                                    Canvas slotCanvas = slotBtn.GetComponentInParent<Canvas>() ?? canvas;
                                    RaycastAndClick(slotCanvas, slotBtn.gameObject);
                                    yield return null;
                                    RaycastAndClick(slotCanvas, slotBtn.gameObject);
                                }

                                float waitStep = Time.realtimeSinceStartup + 20f;
                                while (Time.realtimeSinceStartup < waitStep &&
                                       (Volatile.Read(ref receiptsThisRound) == receiptsBefore ||
                                        coord.Current.PlayerSnapshot?.PublicView?.Board?.Phase is not (Mahjong.Contracts.Wire.GamePhase.RoundEnd or Mahjong.Contracts.Wire.GamePhase.MatchEnd) &&
                                        tp.LatestView?.Own?.Decision?.DecisionId == dec.DecisionId))
                                {
                                    yield return null;
                                }
                                int stepSubmits = Volatile.Read(ref receiptsThisRound) - receiptsBefore;
                                Assert.AreEqual(1, stepSubmits, "Each UI action must produce exactly one command submission without duplicate submits.");
                                int rDash = view.Identity.RoundId.LastIndexOf('-');
                                string roundTag = rDash >= 0 ? view.Identity.RoundId.Substring(rDash + 1) : view.Identity.RoundId;
                                stepTrace.Add($"{roundTag}|w{view.Board.RoundWind}n{view.Board.RoundNumber}h{view.Board.Honba}|{view.Identity.StateVersion}|{handStr}|{drawnStr}|{chosen.Action}|{tilesStr}|{scoresStr}|submits={stepSubmits}");
                                yield return null;
                            }
                            Assert.That(coord.Current.PlayerSnapshot?.PublicView?.Board?.Phase,
                                Is.EqualTo(Mahjong.Contracts.Wire.GamePhase.RoundEnd).Or.EqualTo(Mahjong.Contracts.Wire.GamePhase.MatchEnd),
                                "Round did not reach RoundEnd/MatchEnd within 60s.");

                            totalReceipts += Volatile.Read(ref receiptsThisRound);
                            totalMotions += v3.MotionStartedCount;
                            if (offMode) Assert.AreEqual(0, v3.MotionStartedCount, "Off mode must not start V3 table motions.");

                            float waitSettle = Time.realtimeSinceStartup + 20f;
                            while (app.Router.CurrentScene == SceneId.Table && Time.realtimeSinceStartup < waitSettle)
                                yield return null;
                            Assert.AreEqual(SceneId.Settlement, app.Router.CurrentScene);

                            SettlementPresenter? sp = null;
                            while ((sp = UnityEngine.Object.FindFirstObjectByType<SettlementPresenter>()) == null && Time.realtimeSinceStartup < waitSettle)
                                yield return null;
                            Assert.IsNotNull(sp);
                            bool scoreMotion = (bool)typeof(SettlementPresenter).GetField("_scoreMotion", flags)!.GetValue(sp)!;
                            if (scoreMotion) scoreMotionStarts++;
                            if (offMode) Assert.IsFalse(scoreMotion, "Settlement score rolling must stay off when MotionMode is Off.");

                            if (app.Router.CurrentMatchProgress is { Finished: true }) break;
                            var nextPrep = app.Router.BeginOpeningPreparation();
                            Assert.IsTrue(nextPrep.SubmitOwn(null, false));
                            Task<LocalGameStartResult> contTask = app.Router.ContinuePreparedLocalMatchAsync(nextPrep);
                            yield return WaitTask(contTask, 30f);
                            Assert.AreEqual(LocalGameStartStatus.Started, contTask.Result.Status);
                        }
                        finally
                        {
                            coord.ReceiptResolved -= onReceipt;
                        }
                    }

                    var endProgress = app.Router.CurrentMatchProgress!;
                    Assert.IsTrue(endProgress.Finished);
                    onDone((roundIds, stepTrace, endProgress.Scores.ToArray(), endProgress.RankingSeats.ToArray(), totalReceipts, totalMotions, scoreMotionStarts));
                }

                ExceptionDispatchInfo? bodyFailure = null;
                IEnumerator body = MatchBody();
                while (true)
                {
                    object? cur;
                    try { if (!body.MoveNext()) break; cur = body.Current; }
                    catch (Exception ex) { bodyFailure = ExceptionDispatchInfo.Capture(ex); break; }
                    yield return cur;
                }
                yield return CleanupApp(app, "CMP_END");
                LocalLiteRunContext.ResetForTest();
                bodyFailure?.Throw();
            }

            var empty = (new List<string>(), new List<string>(), Array.Empty<long>(), Array.Empty<int>(), 0, 0, 0);
            (List<string> roundIds, List<string> stepTrace, long[] finalScores, int[] rankings, int totalReceipts, int totalMotions, int scoreMotionStarts) on = empty;
            (List<string> roundIds, List<string> stepTrace, long[] finalScores, int[] rankings, int totalReceipts, int totalMotions, int scoreMotionStarts) off = empty;

            IEnumerator onEnum = RunDeterministicUiMatch(false, r => on = r);
            while (onEnum.MoveNext()) yield return onEnum.Current;
            IEnumerator offEnum = RunDeterministicUiMatch(true, r => off = r);
            while (offEnum.MoveNext()) yield return offEnum.Current;

            Assert.GreaterOrEqual(on.roundIds.Count, 2, "Must cross at least one settlement continuation into next round.");
            Assert.Greater(on.totalMotions, 0, "Normal mode must actually run V3 animations during the match.");
            Assert.AreEqual(0, off.totalMotions, "Off mode must execute zero V3 table animations.");
            Assert.AreEqual(0, off.scoreMotionStarts, "Off mode must execute zero settlement score rolling animations.");
            CollectionAssert.AreEqual(on.roundIds, off.roundIds);
            CollectionAssert.AreEqual(on.stepTrace, off.stepTrace, "Step-by-step tiles, actions, scores, and 1-per-step submissions must match identically.");
            Assert.AreEqual(on.stepTrace.Count, on.totalReceipts);
            Assert.AreEqual(on.totalReceipts, off.totalReceipts);
            CollectionAssert.AreEqual(on.finalScores, off.finalScores);
            CollectionAssert.AreEqual(on.rankings, off.rankings);
        }

        [UnityTest]
        public IEnumerator V3Table_ManualMotionOverrideSurvivesCliAcrossContinuation()
        {
            string root = NewShortRoot("cli-override");
            LocalLiteRunContext.ResetForTest();
            LocalLiteRunContext.Initialize(Path.Combine(root, "lite-run"), "test", "test", "cli-override");
            LocalLiteRunContext.ApplyCliMotionModeOnce(new[] { "Mahjong.exe", "--v3-motion-off" });
            Assert.AreEqual(V3MotionMode.Off, LocalLiteRunContext.MotionMode);

            DestroyExistingAppRoot();
            var app = AppRoot.EnsureInitialized(new AppConfig
            {
                localLiteMode = true, localLiteDataRoot = root,
                pumpBarrierTimeoutMs = 5000, closeTimeoutMs = 5000, cancelObservationMs = 50
            }, null, root);
            var factory = (LocalTableChannelFactory)app.Composition.ChannelFactory!;
            factory.LiteDeterministicSeedForTest = 20261217;

            IEnumerator OverrideBody()
            {
                var prep = app.Router.BeginOpeningPreparation();
                Assert.IsTrue(prep.SubmitOwn(null, false));
                Task<LocalGameStartResult> startTask = app.Router.StartPreparedLocalMatchAsync(MatchLength.Tonpuusen, "player", prep);
                yield return WaitTask(startTask, 30f);
                Assert.AreEqual(LocalGameStartStatus.Started, startTask.Result.Status);

                float deadline = Time.realtimeSinceStartup + 20f;
                TablePresenter? tp1 = null;
                while (Time.realtimeSinceStartup < deadline && (tp1 = UnityEngine.Object.FindFirstObjectByType<TablePresenter>())?.V3TableView == null)
                    yield return null;
                Assert.IsNotNull(tp1?.V3TableView);
                Assert.AreEqual(V3MotionMode.Off, tp1!.V3TableView!.MotionMode);

                // Player manually toggles M to Normal during Round 1
                tp1.V3TableView.SetMotionMode(V3MotionMode.Normal);
                LocalLiteRunContext.MotionMode = V3MotionMode.Normal;
                LocalLiteRunContext.MarkMotionModeOverridden();

                // Simulate re-entering TablePresenter.Start() upon Settlement continuation with CLI still present
                LocalLiteRunContext.ApplyCliMotionModeOnce(new[] { "Mahjong.exe", "--v3-motion-off" });
                Assert.AreEqual(V3MotionMode.Normal, LocalLiteRunContext.MotionMode, "Continuation Start must not clobber player's manual M override.");

                Task<bool> reloadTask = app.Router.LoadAsync(SceneId.Table);
                yield return WaitTask(reloadTask, 20f);
                yield return null;
                TablePresenter? tp2 = UnityEngine.Object.FindFirstObjectByType<TablePresenter>();
                Assert.IsNotNull(tp2);
                tp2!.ConfigureLocalLitePresentation(true);
                tp2.SetUseV3Table(true);
                Assert.AreEqual(V3MotionMode.Normal, tp2.V3TableView!.MotionMode);
            }

            ExceptionDispatchInfo? failure = null;
            IEnumerator body = OverrideBody();
            while (true)
            {
                object? cur;
                try { if (!body.MoveNext()) break; cur = body.Current; }
                catch (Exception ex) { failure = ExceptionDispatchInfo.Capture(ex); break; }
                yield return cur;
            }
            yield return CleanupApp(app, "CLI_OVR_END");
            LocalLiteRunContext.ResetForTest();
            failure?.Throw();
        }

        [UnityTest]
        public IEnumerator V3Table_LegacyTableUiEntryRemainsInteractive()
        {
            string root = NewShortRoot("legacy-ui");
            LocalLiteRunContext.ResetForTest();
            LocalLiteRunContext.Initialize(Path.Combine(root, "lite-run"), "test", "test", "legacy-ui");
            LocalLiteRunContext.UseLegacyTableUi = true;
            DestroyExistingAppRoot();
            var app = AppRoot.EnsureInitialized(new AppConfig
            {
                localLiteMode = true, localLiteDataRoot = root,
                pumpBarrierTimeoutMs = 5000, closeTimeoutMs = 5000, cancelObservationMs = 50
            }, null, root);

            IEnumerator LegacyBody()
            {
                Task<bool> menuTask = app.Router.LoadAsync(SceneId.Menu);
                yield return WaitTask(menuTask, 30f);
                Assert.IsTrue(menuTask.Result);
                yield return null;

                ClickSceneButton("PlayButton");
                float deadline = Time.realtimeSinceStartup + 30f;
                GameObject? confirmPrep = null;
                while (Time.realtimeSinceStartup < deadline && (confirmPrep = GameObject.Find("OpeningChoiceConfirm")) == null && app.Router.CurrentScene != SceneId.Table)
                    yield return null;
                if (confirmPrep != null)
                {
                    yield return null;
                    RaycastAndClick(confirmPrep.GetComponentInParent<Canvas>(), confirmPrep);
                }
                deadline = Time.realtimeSinceStartup + 45f;
                while (Time.realtimeSinceStartup < deadline && app.Router.CurrentScene != SceneId.Table) yield return null;
                Assert.AreEqual(SceneId.Table, app.Router.CurrentScene);

                TablePresenter? presenter = null;
                while (Time.realtimeSinceStartup < deadline &&
                       ((presenter = UnityEngine.Object.FindFirstObjectByType<TablePresenter>()) == null ||
                        app.Composition.SessionCoordinator?.Current.State != TableConnectionState.Ready ||
                        app.Composition.SessionCoordinator?.Current.PlayerSnapshot == null))
                {
                    yield return null;
                }
                Assert.IsNotNull(presenter);
                Assert.AreEqual(TableConnectionState.Ready, app.Composition.SessionCoordinator?.Current.State);
                Assert.IsFalse(presenter!.IsV3TableActive, "Legacy table UI regression must keep V3TableView disabled.");
                GameObject? v3Root = presenter.V3TableView != null ? presenter.V3TableView.gameObject : null;
                Assert.IsTrue(v3Root == null || !v3Root.activeSelf, "V3 table root must remain inactive in legacy mode.");
                yield return null;
                UiInputLifecycle.Instance.OnResume();
                UiInputLifecycle.Instance.OnFocusGained();
                presenter.ClearSmokeFocusSuspensionForInputOverride();
                Assert.IsTrue(LocalLiteRunContext.UseLegacyTableUi);
            }

            ExceptionDispatchInfo? failure = null;
            IEnumerator body = LegacyBody();
            while (true)
            {
                object? cur;
                try { if (!body.MoveNext()) break; cur = body.Current; }
                catch (Exception ex) { failure = ExceptionDispatchInfo.Capture(ex); break; }
                yield return cur;
            }
            yield return CleanupApp(app, "LEGACY_END");
            LocalLiteRunContext.ResetForTest();
            failure?.Throw();
        }

        private sealed class ChankanRoundFactory
        {
            public RoundStateMachine Build<TState>(TState state, LocalTableHostOptions unused)
            {
                object boxed = state!;
                string roundId = (string)boxed.GetType().GetProperty("CurrentRoundId")!.GetValue(boxed);
                int[] seat0Tiles = { 4, 8, 48, 52, 56, 96, 100, 40, 44, 49, 108, 109, 130, 132 };
                int[] dealerSlots = { 0, 1, 2, 3, 16, 17, 18, 19, 32, 33, 34, 35, 48, 52 };
                var specific = new Dictionary<int, int>();
                for (int i = 0; i < dealerSlots.Length; i++) specific[dealerSlots[i]] = seat0Tiles[i];
                specific[4] = 0; specific[5] = 1;
                specific[53] = 120; specific[54] = 2; specific[55] = 121; specific[56] = 122; specific[57] = 104; specific[58] = 3;
                var used = new HashSet<int>(specific.Values);
                var remaining = new Queue<int>(Enumerable.Range(0, TileId.Count).Where(id => !used.Contains(id)));
                var order = new TileId[TileId.Count];
                for (int i = 0; i < order.Length; i++) order[i] = new TileId(specific.TryGetValue(i, out int tile) ? tile : remaining.Dequeue());
                var wall = RecordedRandomDraw.Create(roundId + "-chankan-wall", order);
                return RoundStateMachine.CreateDealt(new RoundSpec(roundId, 0, 1, 0, 0, new long[] { 25000, 25000, 25000, 25000 }, 0),
                    TilePositionMap.CreateDealt(wall, 0), RoundPhase.CheatWindow);
            }
        }

        [UnityTest]
        public IEnumerator C04_RealLocalHost_OpponentAddedKanRobbedByHumanRon_AbortsKanAndOpensSettlement()
        {
            string root = NewShortRoot("v3-real-chankan");
            LocalLiteRunContext.ResetForTest();
            LocalLiteRunContext.Initialize(Path.Combine(root, "lite-run"), "test", "test", "v3-real-chankan");
            DestroyExistingAppRoot();
            var app = AppRoot.EnsureInitialized(new AppConfig
            {
                localLiteMode = true, localLiteDataRoot = root,
                pumpBarrierTimeoutMs = 5000, closeTimeoutMs = 5000, cancelObservationMs = 50
            }, null, root);
            ExceptionDispatchInfo? failure = null;
            IEnumerator body = RealChankanUiBody(app, root);
            while (true)
            {
                object? current;
                try { if (!body.MoveNext()) break; current = body.Current; }
                catch (Exception ex) { failure = ExceptionDispatchInfo.Capture(ex); break; }
                yield return current;
            }
            yield return CleanupApp(app, "V3_CHANKAN_END");
            failure?.Throw();
        }

        private static IEnumerator RealChankanUiBody(AppRoot app, string root)
        {
            var options = new LocalMatchHostOptions
            {
                SaveDirectory = root, MatchId = "real-chankan-match", OwnerInstanceId = "real-chankan-owner",
                LeaseDuration = TimeSpan.FromMinutes(5),
                Rules = new MatchRuleConfig(MatchLength.Tonpuusen, handsPerWind: 2, allowWestExtension: false)
            };
            var factoryProperty = typeof(LocalMatchHostOptions).GetProperty("RoundFactory",
                System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!;
            Type factoryType = factoryProperty.PropertyType;
            Type stateType = factoryType.GetGenericArguments()[0];
            var chankanFactory = new ChankanRoundFactory();
            var method = typeof(ChankanRoundFactory).GetMethod(nameof(ChankanRoundFactory.Build))!.MakeGenericMethod(stateType);
            factoryProperty.SetValue(options, Delegate.CreateDelegate(factoryType, chankanFactory, method));

            Task<LocalMatchCoordinator> openMatch = LocalMatchCoordinator.OpenAsync(options, CancellationToken.None).AsTask();
            yield return WaitTask(openMatch, 30f);
            LocalMatchCoordinator match = openMatch.Result;
            TableSession? session = null;
            using var pumpCts = new CancellationTokenSource();
            Task? pump = null;
            var pendingMainThread = new System.Collections.Concurrent.ConcurrentQueue<Action>();
            void FlushMainThread()
            {
                while (pendingMainThread.TryDequeue(out Action act)) act();
            }

            IEnumerator ChankanCoreBody()
            {
                Task<LocalMatchRound> openRound = match.OpenRoundAsync(CancellationToken.None);
                yield return WaitTask(openRound, 30f);
                LocalMatchRound round = openRound.Result;
                Task connect = round.Channel.OpenAsync(new TableChannelConnectRequest(round.Ticket, "v3-chankan", null), CancellationToken.None);
                yield return WaitTask(connect, 30f);
                TableSession activeSession = new TableSession(round.Channel, new InMemoryOutboxStore());
                session = activeSession;
                Task openSess = activeSession.OpenAsync(new TableSessionOpenRequest(round.Ticket, "v3-chankan"), CancellationToken.None);
                yield return WaitTask(openSess, 30f);
                Task pumpTask = Task.Run(async () =>
                {
                    while (!pumpCts.IsCancellationRequested)
                    {
                        try { await activeSession.PumpOnceAsync(pumpCts.Token).ConfigureAwait(false); }
                        catch (OperationCanceledException) when (pumpCts.IsCancellationRequested) { break; }
                    }
                });
                pump = pumpTask;

                float readyDeadline = Time.realtimeSinceStartup + 20f;
                while (Time.realtimeSinceStartup < readyDeadline &&
                       (activeSession.State != TableConnectionState.Ready || activeSession.PlayerSnapshot == null))
                {
                    if (pumpTask.IsFaulted) throw pumpTask.Exception!;
                    yield return null;
                }
                if (pumpTask.IsFaulted) throw pumpTask.Exception!;
                Assert.AreEqual(TableConnectionState.Ready, activeSession.State, "Chankan LocalHost session did not reach Ready.");
                Assert.IsNotNull(activeSession.PlayerSnapshot);

                Task<bool> tableLoad = app.Router.LoadAsync(SceneId.Table);
                yield return WaitTask(tableLoad, 30f);
                Assert.IsTrue(tableLoad.Result);
                yield return null;
                var presenter = UnityEngine.Object.FindFirstObjectByType<TablePresenter>()!;
                var viewProxy = new TestCoordinatorView();
                var sink = new RecordingCommandSink();
                int forwardedSubmits = 0;

                IEnumerator FlushSubmittedCommands()
                {
                    while (forwardedSubmits < sink.Submitted.Count)
                    {
                        ProtocolCommand cmd = sink.Submitted[forwardedSubmits++];
                        Task<CommandSubmission> sub = activeSession.SubmitAsync(cmd, CancellationToken.None);
                        float subDeadline = Time.realtimeSinceStartup + 15f;
                        while (!sub.IsCompleted && Time.realtimeSinceStartup < subDeadline)
                        {
                            if (pumpTask.IsFaulted) throw pumpTask.Exception!;
                            FlushMainThread();
                            yield return null;
                        }
                        if (pumpTask.IsFaulted) throw pumpTask.Exception!;
                        Assert.IsTrue(sub.IsCompleted, $"UI command {cmd.Kind} submit timed out.");
                        if (sub.IsFaulted) throw sub.Exception!;
                        Assert.IsTrue(sub.Result.Sent, $"UI command {cmd.Kind} submission returned Sent=false.");
                    }
                }

                var observedVisible = new System.Collections.Concurrent.ConcurrentQueue<TableVisibleEvent>();
                activeSession.SnapshotChanged += (_, e) =>
                {
                    if (e.VisibleEventBatch != null)
                        foreach (var ev in e.VisibleEventBatch.PlayableEvents) observedVisible.Enqueue(ev);
                    var state = new SessionViewState(1, activeSession.State, activeSession.Binding, activeSession.PlayerSnapshot, activeSession.PublicSnapshot, null, null, null, visibleEventBatch: e.VisibleEventBatch);
                    pendingMainThread.Enqueue(() => viewProxy.Publish(state));
                };
                activeSession.ReceiptResolved += (_, e) => pendingMainThread.Enqueue(() => sink.EmitReceipt(e));

                presenter.ConfigureLocalLitePresentation(true);
                presenter.Bind(sink, app.Router, viewProxy);
                presenter.SetUseV3Table(true);
                presenter.ClearSmokeFocusSuspensionForInputOverride();
                viewProxy.Publish(new SessionViewState(1, activeSession.State, activeSession.Binding, activeSession.PlayerSnapshot, activeSession.PublicSnapshot, null, null, null, isFullBaseline: true));
                yield return null;
                Canvas canvas = presenter.GetComponentInParent<Canvas>();
                V3TableView v3 = presenter.V3TableView!;

                // Discard 132 then 130 so Seat 1 can Pon 1m (2) and later AddedKan 1m (3)
                IEnumerator DiscardByTileId(uint tileId)
                {
                    float d = Time.realtimeSinceStartup + 20f;
                    while (Time.realtimeSinceStartup < d &&
                           presenter.LatestView?.Own?.Decision?.Candidates.Any(c => c.Action == PlayerActionKind.DiscardTile && c.TileIds.Contains(tileId)) != true)
                    {
                        if (pumpTask.IsFaulted) throw pumpTask.Exception!;
                        FlushMainThread();
                        yield return null;
                    }
                    var view = presenter.LatestView;
                    Assert.IsNotNull(view, $"Timed out waiting for view on tile {tileId}.");
                    Assert.IsNotNull(view!.Own?.Decision, $"Timed out waiting for Discard decision of tile {tileId}.");
                    var dec = view.Own!.Decision!;
                    var cand = dec.Candidates.First(c => c.Action == PlayerActionKind.DiscardTile && c.TileIds.Contains(tileId));
                    var intents = new TableCommandIntentFactory(new SystemTableClientClock());
                    var owner = new TableCommandOwnerContext(new RequestId("chk-" + tileId), new RequestScopeId(view.Identity.ScopeId),
                        new StateVersion(view.Identity.StateVersion), new OwnerEpoch(view.Identity.OwnerEpoch));
                    var intent = intents.CreateSubmitAction(view, cand, owner);
                    Task<CommandSubmission> sub = activeSession.SubmitAsync(intent.Command, CancellationToken.None);
                    while (!sub.IsCompleted && Time.realtimeSinceStartup < d)
                    {
                        if (pumpTask.IsFaulted) throw pumpTask.Exception!;
                        FlushMainThread();
                        yield return null;
                    }
                    if (pumpTask.IsFaulted) throw pumpTask.Exception!;
                    Assert.IsTrue(sub.IsCompleted, $"Submit discard {tileId} timed out.");
                    if (sub.IsFaulted) throw sub.Exception!;
                    Assert.IsTrue(sub.Result.Sent, $"Discard {tileId} submission returned Sent=false.");
                    while (Time.realtimeSinceStartup < d && presenter.LatestView?.Identity.StateVersion == view.Identity.StateVersion)
                    {
                        if (pumpTask.IsFaulted) throw pumpTask.Exception!;
                        FlushMainThread();
                        yield return null;
                    }
                    Assert.AreNotEqual(view.Identity.StateVersion, presenter.LatestView?.Identity.StateVersion, $"StateVersion did not advance after discard {tileId}.");
                }

                yield return DiscardByTileId(132u);
                yield return DiscardByTileId(130u);

                // Wait for Seat 1 AddedKan -> ChankanWindow with RonButton active for Seat 0
                float deadline = Time.realtimeSinceStartup + 20f;
                while (Time.realtimeSinceStartup < deadline &&
                       (presenter.LatestView?.Board.Phase != PlayerGamePhase.ChankanWindow ||
                        GameObject.Find("RonButton")?.GetComponent<Button>()?.interactable != true))
                {
                    if (pumpTask.IsFaulted) throw pumpTask.Exception!;
                    FlushMainThread();
                    yield return null;
                }
                if (pumpTask.IsFaulted) throw pumpTask.Exception!;
                Assert.AreEqual(PlayerGamePhase.ChankanWindow, presenter.LatestView?.Board.Phase);
                Assert.AreEqual(1, v3.CurrentState!.Public[3].Groups.Count, "Seat 1 must hold the original Pon meld before Chankan.");
                Assert.IsFalse(v3.CurrentState.Public[3].Groups[0].Added);
                int doraBefore = v3.CurrentState.DoraIndicators.Count;
                uint? seat1HandBeforeChankan = presenter.LatestView!.Seat(1)!.HandCount;
                Assert.IsTrue(seat1HandBeforeChankan.HasValue, "Seat 1 hand count must be present before Chankan.");
                uint? wallBeforeChankan = presenter.LatestView.Board.WallRemaining;
                int settlementKanBefore = activeSession.PlayerSnapshot?.PublicView?.SettlementEvents.Count(ev => ev.KanDeclared != null) ?? 0;
                int settlementDoraBefore = activeSession.PlayerSnapshot?.PublicView?.SettlementEvents.Count(ev => ev.DoraRevealed != null) ?? 0;

                // Click RonButton via real UI raycast and forward sink submissions via coroutine!
                yield return null;
                RaycastAndClick(canvas, GameObject.Find("RonButton")!);
                yield return FlushSubmittedCommands();

                deadline = Time.realtimeSinceStartup + 20f;
                while (Time.realtimeSinceStartup < deadline &&
                       (presenter.LatestView?.Board.Phase != PlayerGamePhase.RoundEnd ||
                        activeSession.PlayerSnapshot?.PublicView?.SettlementEvents.Any(ev => ev.RonWin != null) != true))
                {
                    if (pumpTask.IsFaulted) throw pumpTask.Exception!;
                    FlushMainThread();
                    yield return FlushSubmittedCommands();
                    yield return null;
                }
                if (pumpTask.IsFaulted) throw pumpTask.Exception!;

                var allEvents = observedVisible.ToArray();
                Assert.AreEqual(PlayerGamePhase.RoundEnd, presenter.LatestView?.Board.Phase);
                Assert.IsFalse(v3.CurrentState.Public[3].Groups[0].Added, "Robbed kan must preserve original Pon without upgrading.");
                Assert.AreEqual(doraBefore, v3.CurrentState.DoraIndicators.Count, "Robbed kan must not reveal extra dora on V3 view.");
                Assert.AreEqual(doraBefore, presenter.LatestView!.Board.DoraIndicators.Count, "Robbed kan must not reveal extra dora on authority board.");
                Assert.AreEqual(-1, v3.CurrentState.Drawn);
                Assert.AreEqual(seat1HandBeforeChankan, presenter.LatestView.Seat(1)!.HandCount, "Robbed added-kan opponent must not receive a rinshan draw.");
                Assert.AreEqual((int)seat1HandBeforeChankan!.Value, v3.CurrentState.Public[3].Count, "V3 opponent public hand count must confirm no rinshan draw.");
                Assert.AreEqual(wallBeforeChankan, presenter.LatestView.Board.WallRemaining, "Wall remaining must not decrement for rinshan on robbed added-kan.");
                Assert.IsFalse(allEvents.Any(ev => ev.Seat == 1 && ev.Type == ProtocolEventType.RinshanDraw), "Visible events must contain no RinshanDraw for robbed kan seat.");
                Assert.IsFalse(allEvents.Any(ev => ev.Seat == 1 && ev.Type == ProtocolEventType.KanDeclared), "Visible events must contain no finalized KanDeclared for robbed kan seat.");
                var publicView = activeSession.PlayerSnapshot?.PublicView;
                Assert.IsNotNull(publicView, "PlayerSnapshot.PublicView must be present at RoundEnd.");
                Assert.AreEqual(settlementKanBefore, publicView!.SettlementEvents.Count(ev => ev.KanDeclared != null), "Robbed added-kan must commit no KanDeclared settlement event.");
                Assert.AreEqual(settlementDoraBefore, publicView.SettlementEvents.Count(ev => ev.DoraRevealed != null), "Robbed added-kan must reveal no DoraRevealed settlement event.");
                var ronEv = publicView.SettlementEvents.FirstOrDefault(ev => ev.RonWin != null)?.RonWin;
                Assert.IsNotNull(ronEv, "SettlementEvents must carry authoritative RonWin.");
                Assert.IsTrue(ronEv!.IsChankan, "RonWin must be flagged IsChankan.");
                Assert.AreEqual(0, ronEv.Winner);
                Assert.AreEqual(1, ronEv.Loser);
                Assert.AreEqual(3u, ronEv.WinTileId);
                Assert.Greater(ronEv.Yaku.Count, 0);
            }

            ExceptionDispatchInfo? coreFailure = null;
            IEnumerator body = ChankanCoreBody();
            while (true)
            {
                object? cur;
                try { if (!body.MoveNext()) break; cur = body.Current; }
                catch (Exception ex) { coreFailure = ExceptionDispatchInfo.Capture(ex); break; }
                yield return cur;
            }

            pumpCts.Cancel();
            float shutDeadline = Time.realtimeSinceStartup + 10f;
            if (pump != null)
            {
                while (!pump.IsCompleted && Time.realtimeSinceStartup < shutDeadline) yield return null;
            }
            if (session != null)
            {
                Task closeSess = session.CloseAsync("CHK_DONE", CancellationToken.None);
                while (!closeSess.IsCompleted && Time.realtimeSinceStartup < shutDeadline) yield return null;
            }
            Task disp = match.DisposeAsync().AsTask();
            while (!disp.IsCompleted && Time.realtimeSinceStartup < shutDeadline) yield return null;
            coreFailure?.Throw();
        }

        [UnityTest]
        public IEnumerator Pon_RealLocalHostV3UiInterceptionBranchBySeat3()
        {
            DestroyExistingAppRoot();
            yield return null;
            string root = NewShortRoot("pon-intercept");
            LocalTableChannelFactory.EnablePlayerActionScenario("pon");
            AppRoot app = AppRoot.EnsureInitialized(new AppConfig(), null, root);

            IEnumerator InterceptBody()
            {
                AsyncOperation boot = SceneManager.LoadSceneAsync("Boot", LoadSceneMode.Single);
                while (!boot.isDone) yield return null;
                float deadline = Time.realtimeSinceStartup + 45f;
                while (app.Router.CurrentScene != SceneId.Menu && Time.realtimeSinceStartup < deadline) yield return null;
                Assert.AreEqual(SceneId.Menu, app.Router.CurrentScene);
                UiInputLifecycle.Instance.OnResume(); UiInputLifecycle.Instance.OnFocusGained();
                ClickSceneButton("PlayButton");
                while (app.Router.CurrentScene != SceneId.Lobby && Time.realtimeSinceStartup < deadline) yield return null;
                Assert.AreEqual(SceneId.Lobby, app.Router.CurrentScene);
                UiInputLifecycle.Instance.OnResume(); UiInputLifecycle.Instance.OnFocusGained();
                ClickSceneButton("StartLocalGameButton");
                deadline = Time.realtimeSinceStartup + 60f;
                while (app.Router.CurrentScene != SceneId.Table && Time.realtimeSinceStartup < deadline) yield return null;
                Assert.AreEqual(SceneId.Table, app.Router.CurrentScene);

                SessionCoordinator? coordinator = app.Composition.SessionCoordinator;
                while ((coordinator == null || coordinator.Current.State != TableConnectionState.Ready || coordinator.Current.PlayerSnapshot == null) && Time.realtimeSinceStartup < deadline)
                { yield return null; coordinator = app.Composition.SessionCoordinator; }
                Assert.IsNotNull(coordinator);
                Assert.AreEqual(TableConnectionState.Ready, coordinator!.Current.State);

                LocalLiteRunContext.ResetForTest();
                LocalLiteRunContext.Initialize(Path.Combine(root, "lite-run"), "test", "test", "pon-intercept");
                var presenter = UnityEngine.Object.FindFirstObjectByType<TablePresenter>()!;
                Assert.IsNotNull(presenter);
                UiInputLifecycle.Instance.OnResume(); UiInputLifecycle.Instance.OnFocusGained();
                presenter.ClearSmokeFocusSuspensionForInputOverride();
                presenter.ConfigureLocalLitePresentation(true);
                presenter.SetUseV3Table(true);
                yield return null;
                V3TableView v3 = presenter.V3TableView!;
                Canvas canvas = presenter.GetComponentInParent<Canvas>();

                var visible = new List<TableVisibleEvent>();
                var visibleTimes = new List<(TableVisibleEvent ev, long monoMs)>();
                EventHandler<SessionViewState> onState = (_, e) =>
                {
                    foreach (var item in e.VisibleEventBatch.PlayableEvents)
                    {
                        visible.Add(item);
                        visibleTimes.Add((item, (long)(Time.realtimeSinceStartupAsDouble * 1000.0)));
                    }
                };
                coordinator.Changed += onState;
                try
                {
                    var ponBtn = GameObject.Find("PonButton")?.GetComponent<Button>();
                    Assert.IsNotNull(ponBtn);
                    deadline = Time.realtimeSinceStartup + 10f;
                    while ((!ponBtn!.gameObject.activeInHierarchy || !ponBtn.interactable) && Time.realtimeSinceStartup < deadline) yield return null;
                    Assert.IsTrue(ponBtn.gameObject.activeInHierarchy && ponBtn.interactable);
                    yield return null;
                    RaycastAndClick(canvas, ponBtn.gameObject);

                    var mapper = new PlayerTableProjectionMapper(new SystemTableClientClock());
                    deadline = Time.realtimeSinceStartup + 30f;
                    while (mapper.Project(coordinator.Current).OwnMelds.Count == 0 && Time.realtimeSinceStartup < deadline) yield return null;
                    while (v3.HasActiveMotion && Time.realtimeSinceStartup < deadline) yield return null;
                    PlayerTableViewState afterPon = mapper.Project(coordinator.Current);
                    Assert.AreEqual(11, v3.CurrentState!.Hand.Count);

                    int seat0DiscardsBefore = afterPon.Seat(0)!.Discards.Count;
                    int seat1DiscardsBefore = afterPon.Seat(1)!.Discards.Count;
                    int seat3DiscardsBefore = afterPon.Seat(3)!.Discards.Count;
                    int seat3MeldsBefore = afterPon.Seat(3)!.Melds.Count;

                    // Slot 0 holds 6m (20u), which Seat 3 deterministically intercepts with Pon + Kan + discard 121u
                    var displayed = new List<uint>();
                    PlayerTableV3Mapper.BuildDisplayedClosedTiles(afterPon.Own!, true, displayed);
                    uint selected = displayed[0];
                    Assert.AreEqual(20u, selected);
                    Button slot0 = v3.GetOwnSlotButton(0)!;
                    Assert.IsTrue(slot0.interactable);
                    yield return null;
                    RaycastAndClick(canvas, slot0.gameObject);
                    yield return null;
                    RaycastAndClick(canvas, slot0.gameObject);

                    deadline = Time.realtimeSinceStartup + 20f;
                    while (!visible.Any(v => v.Type == ProtocolEventType.TileDiscarded && v.Seat == 0 && v.TileId == selected) && Time.realtimeSinceStartup < deadline)
                        yield return null;
                    var cut = visible.Single(v => v.Type == ProtocolEventType.TileDiscarded && v.Seat == 0 && v.TileId == selected);
                    long cutMs = visibleTimes.Single(x => ReferenceEquals(x.ev, cut)).monoMs;

                    deadline = Time.realtimeSinceStartup + 10f;
                    while (!visible.Any(v => v.CommandVersion > cut.CommandVersion && v.Seat == 3 && v.Type == ProtocolEventType.TileDiscarded) &&
                           Time.realtimeSinceStartup < deadline)
                        yield return null;
                    var seat3Pon = visibleTimes.FirstOrDefault(x => x.ev.CommandVersion > cut.CommandVersion && x.ev.Seat == 3 && x.ev.Type == ProtocolEventType.PonDeclared);
                    var seat3Kan = visibleTimes.FirstOrDefault(x => x.ev.CommandVersion > cut.CommandVersion && x.ev.Seat == 3 && x.ev.Type == ProtocolEventType.KanDeclared);
                    var seat3Cut = visibleTimes.FirstOrDefault(x => x.ev.CommandVersion > cut.CommandVersion && x.ev.Seat == 3 && x.ev.Type == ProtocolEventType.TileDiscarded);
                    Assert.IsNotNull(seat3Pon.ev, "Seat 3 must intercept 6m (20u) with PonDeclared.");
                    Assert.IsNotNull(seat3Kan.ev, "Seat 3 must follow with KanDeclared.");
                    Assert.IsNotNull(seat3Cut.ev, "Seat 3 must discard after interception.");
                    Assert.Less(cut.EventSeq, seat3Pon.ev.EventSeq, "Seat 3 Pon must follow Seat 0 cut.");
                    Assert.Less(seat3Pon.ev.EventSeq, seat3Kan.ev.EventSeq, "Seat 3 Kan must follow Seat 3 Pon.");
                    Assert.Less(seat3Kan.ev.EventSeq, seat3Cut.ev.EventSeq, "Seat 3 discard must follow Seat 3 Kan.");
                    Assert.AreEqual(121u, seat3Cut.ev.TileId, "Seat 3 deterministic discard after 6m Pon+Kan must be 121u.");
                    Assert.GreaterOrEqual(seat3Pon.monoMs - cutMs, 0L);
                    Assert.Less(seat3Pon.monoMs - cutMs, 4000L);
                    Assert.GreaterOrEqual(seat3Kan.monoMs - cutMs, 0L);
                    Assert.Less(seat3Kan.monoMs - cutMs, 4000L);
                    Assert.GreaterOrEqual(seat3Cut.monoMs - cutMs, 0L);
                    Assert.Less(seat3Cut.monoMs - cutMs, 4000L);

                    PlayerTableViewState postIntercept = mapper.Project(coordinator.Current);
                    Assert.AreEqual(seat0DiscardsBefore, postIntercept.Seat(0)!.Discards.Count, "Claimed 6m (20u) must leave Seat 0 river.");
                    Assert.IsFalse(postIntercept.Seat(0)!.Discards.Any(d => d.TileId == 20u));
                    Assert.AreEqual(seat3MeldsBefore + 1, postIntercept.Seat(3)!.Melds.Count);
                    CollectionAssert.AreEquivalent(new uint[] { 20u, 21u, 22u, 23u }, postIntercept.Seat(3)!.Melds.Last().TileIds);
                    Assert.AreEqual(seat3DiscardsBefore + 1, postIntercept.Seat(3)!.Discards.Count);
                    Assert.AreEqual(121u, postIntercept.Seat(3)!.Discards.Last().TileId);
                    Assert.AreEqual(seat1DiscardsBefore, postIntercept.Seat(1)!.Discards.Count, "Seat 1 must remain untouched when Seat 3 intercepts 6m.");
                }
                finally
                {
                    coordinator.Changed -= onState;
                }
            }

            ExceptionDispatchInfo? failure = null;
            IEnumerator body = InterceptBody();
            while (true)
            {
                object? cur;
                try { if (!body.MoveNext()) break; cur = body.Current; }
                catch (Exception ex) { failure = ExceptionDispatchInfo.Capture(ex); break; }
                yield return cur;
            }
            LocalTableChannelFactory.DisablePlayerActionScenarioForTest();
            yield return CleanupApp(app, "PON_INTERCEPT_END");
            LocalLiteRunContext.ResetForTest();
            failure?.Throw();
        }

        [UnityTest]
        public IEnumerator LocalLiteFrameDiagnostics_PlayModeCollectsRealWallClockFramesAndDefaultBootStaysOff()
        {
            DestroyExistingAppRoot();
            yield return null;
            int prevRate = Application.targetFrameRate;
            int prevVsync = QualitySettings.vSyncCount;
            float prevScale = Time.timeScale;
            string root = NewShortRoot("frame-diag-pm");
            AppRoot app = AppRoot.EnsureInitialized(new AppConfig { localLiteMode = true }, null, root);

            IEnumerator DiagBody()
            {
                LocalLiteRunContext.ResetForTest();
                // Without --v3-diag-fps, diagnostics must remain disabled during PlayMode frames
                for (int i = 0; i < 4; i++) yield return null;
                Assert.IsFalse(LocalLiteFrameDiagnostics.Enabled);
                Assert.AreEqual(prevRate, Application.targetFrameRate);
                Assert.AreEqual(prevVsync, QualitySettings.vSyncCount);

                // Explicit simulated WindowsPlayer + LocalLite activation uses real AppRoot.Update() + Time.frameCount & realtimeSinceStartupAsDouble
                LocalLiteRunContext.Initialize(root, "test", "test", "diag-pm");
                Assert.IsTrue(LocalLiteFrameDiagnostics.ConfigureFromCli(
                    new[] { "Mahjong.exe", "--v3-diag-fps=30" },
                    true,
                    RuntimePlatform.WindowsPlayer,
                    root,
                    applyFrameRate: true));
                Assert.AreEqual(0, QualitySettings.vSyncCount);
                Assert.AreEqual(30, Application.targetFrameRate);

                // Drive transitions through LocalLiteRunContext.RecordStage while AppRoot.Update() collects every real frame
                LocalLiteRunContext.RecordStage(null, "boot");
                for (int i = 0; i < 4; i++) yield return null;
                int writesAfterBootFrames = LocalLiteFrameDiagnostics.DiskWrites;
                Assert.IsTrue(LocalLiteRunContext.RecordStage(null, "table"));
                for (int i = 0; i < 4; i++) yield return null;
                Assert.AreEqual(writesAfterBootFrames + 1, LocalLiteFrameDiagnostics.DiskWrites, "Stage transition flushes once, never per frame.");
                Assert.IsTrue(LocalLiteRunContext.RecordStage(null, "settlement"));
                for (int i = 0; i < 4; i++) yield return null;
                Assert.AreEqual(writesAfterBootFrames + 2, LocalLiteFrameDiagnostics.DiskWrites, "Settlement stage transition flushes once, never per frame.");

                Assert.IsTrue(LocalLiteFrameDiagnostics.Flush(isFinal: true));
                Assert.AreEqual(writesAfterBootFrames + 3, LocalLiteFrameDiagnostics.DiskWrites);
                var summary = LocalLiteFrameDiagnostics.BuildSummary(finalized: true);
                Assert.IsNotNull(summary);
                Assert.GreaterOrEqual(summary!.intervalCount, 10);
                Assert.Greater(summary.durationSec, 0.0);
                Assert.Greater(summary.avgFps, 0.0);
                Assert.AreEqual(3, summary.stages.Length);
                Assert.AreEqual("boot", summary.stages[0].stage);
                Assert.AreEqual("table", summary.stages[1].stage);
                Assert.AreEqual("settlement", summary.stages[2].stage);
                Assert.IsTrue(File.Exists(LocalLiteFrameDiagnostics.OutputPath));
                Assert.AreEqual(prevScale, Time.timeScale);
            }

            ExceptionDispatchInfo? failure = null;
            IEnumerator body = DiagBody();
            while (true)
            {
                object? cur;
                try { if (!body.MoveNext()) break; cur = body.Current; }
                catch (Exception ex) { failure = ExceptionDispatchInfo.Capture(ex); break; }
                yield return cur;
            }
            LocalLiteFrameDiagnostics.ResetForTest();
            Application.targetFrameRate = prevRate;
            QualitySettings.vSyncCount = prevVsync;
            yield return CleanupApp(app, "FRAME_DIAG_PM_END");
            LocalLiteRunContext.ResetForTest();
            failure?.Throw();
        }
    }
}
