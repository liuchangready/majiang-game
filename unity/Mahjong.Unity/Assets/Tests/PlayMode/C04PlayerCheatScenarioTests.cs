#nullable enable
using System;
using Google.Protobuf;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Mahjong.Client;
using Mahjong.Ai;
using Mahjong.Contracts;
using Mahjong.LocalHost;
using Mahjong.Unity.App;
using Mahjong.Unity.Platform;
using Mahjong.Unity.Table;
using Mahjong.Unity.UI;
using Mahjong.Unity.UI.Prototype;
using Mahjong.Unity.UI.Session;
using NUnit.Framework;
using UnityEngine;
using UnityEngine.SceneManagement;
using UnityEngine.TestTools;
using UnityEngine.UI;
using UnityEngine.EventSystems;

namespace Mahjong.Unity.Tests.PlayMode
{
    /// <summary>
    /// C04-G3 component-level PlayMode proof. It drives the real TablePresenter controls over a
    /// real LocalHost channel composed through C04PlayerCheatChannelFactory. It is intentionally
    /// not a final Windows Player result; the Player probe carries that layer separately.
    /// </summary>
    [TestFixture]
    public sealed class C04PlayerCheatScenarioTests
    {
        private string _root = string.Empty;
        private MainThreadDispatcher? _dispatcher;
        private AppComposition? _composition;
        private SessionCoordinator? _coordinator;
        private TablePresenter? _presenter;
        private C04PlayerCheatChannelFactory? _factory;
        private C04RawFrameCapture? _capture;
        private DispatcherPump? _pump;
        private readonly List<Receipt> _receipts = new List<Receipt>();
        private bool _waitOk;
        private string _advanceDiagnostic = string.Empty;
        private Receipt? _lastReceipt;
        private int _receiptMark;
        private C04PhysicalSnapshot? _snapshot;
        private V3ControlledCallPolicy? _matrixPolicy;
        private IDisposable? _captureGameViewScope;
        private readonly List<C04RawExportAction> _rawActions = new List<C04RawExportAction>();
        private string _producerSmokeRoot = string.Empty;

        [UnitySetUp]
        public IEnumerator SetUp()
        {
            UiThemeProvider.EnsureLineBreakingRules();
            UiInputLifecycle.ResetForTest();
            yield return null;
        }

        [UnityTearDown]
        public IEnumerator TearDown()
        {
            _matrixPolicy?.Release(); _matrixPolicy = null;
            _captureGameViewScope?.Dispose(); _captureGameViewScope = null;
            LocalLiteRunContext.ResetForTest();
            if (_coordinator != null)
            {
                _coordinator.ReceiptResolved -= OnReceiptResolved;
            }

            if (_presenter != null)
            {
                _presenter.Unbind();
            }

            if (_composition != null)
            {
                Task<ShutdownResult> shutdown = _composition.ShutdownAsync("C04_PLAYMODE_TEARDOWN");
                float deadline = Time.realtimeSinceStartup + 15f;
                while (!shutdown.IsCompleted && Time.realtimeSinceStartup < deadline)
                {
                    yield return null;
                }
            }

            if (_pump != null)
            {
                UnityEngine.Object.DestroyImmediate(_pump.gameObject);
                _pump = null;
            }

            _presenter = null;
            _coordinator = null;
            _composition = null;
            _factory = null;
            _capture = null;
            _dispatcher = null;

            try
            {
                if (!string.IsNullOrEmpty(_root) && Directory.Exists(_root))
                {
                    Directory.Delete(_root, true);
                }
            }
            catch
            {
            }
        }

        [UnityTest]
        public IEnumerator RealLocalHostOffTurnSleeveReservationDeliversOnceAndAllowsDiscard()
        {
            yield return RunRealLocalHostOffTurnSleeveReservation(false);
        }

        [UnityTest]
        public IEnumerator RealLocalHostReservedSleeveFlightAndLandingHitTheSameAuthorizedEntity()
        {
            yield return RunRealLocalHostOffTurnSleeveReservation(true);
        }

        private IEnumerator RunRealLocalHostOffTurnSleeveReservation(bool selectReserved)
        {
            yield return OpenAsync(C04PlayerCheatScenario.AuthorizedThreeCheats, true, new ControlledResponsePolicy());
            yield return WaitView(v => v.Identity.IsPrivateAuthorized && v.Own?.Cheat != null && v.Own.Decision != null, 30f);
            Assert.IsTrue(_waitOk);
            _presenter!.ConfigureLocalLitePresentation(true);
            _presenter.SetUseV3Table(true);
            yield return null;
            Assert.IsTrue(_presenter.IsV3TableActive, "V3 table must be active for the visible sleeve choice.");
            var v3 = UnityEngine.Object.FindFirstObjectByType<V3TableView>();
            Assert.IsNotNull(v3);
            var initial = _presenter.LatestView!;
            uint first = ConfirmedInHandDiscardCandidate(initial, initial.Own!.ClosedTiles.First(id => (id >> 2) != 0));
            int firstSlot = v3.CurrentState!.HandTileIds.IndexOf(first);
            if (firstSlot < 0 && v3.CurrentState.DrawnTileId == first) firstSlot = v3.CurrentState.Hand.Count;
            Assert.GreaterOrEqual(firstSlot, 0);
            var firstButton = v3.GetOwnSlotButton(firstSlot)!;
            RaycastClick(firstButton.gameObject);
            yield return null;
            _receiptMark = _receipts.Count;
            RaycastClick(FindButton("DiscardButton").gameObject);
            yield return WaitReceipt(CommandKind.SubmitAction, 15f);
            Assert.IsTrue(_waitOk); Assert.AreEqual("APPLIED", _lastReceipt!.Status);

            float deadline = Time.realtimeSinceStartup + 90f;
            bool activated = false;
            string windowDiagnostic = "no view";
            while (Time.realtimeSinceStartup < deadline)
            {
                var view = _presenter.LatestView;
                if (view?.Board.Phase == PlayerGamePhase.RoundEnd) Assert.Fail("Round ended before the legal off-turn window.");
                if (view != null) windowDiagnostic = "phase=" + view.Board.Phase + " ownTurn=" +
                    (view.Board.CurrentSeat == view.Identity.Seat) + " decision=" + (view.Own?.Decision != null) +
                    " window=" + !string.IsNullOrEmpty(view.Own?.Cheat?.WindowId) +
                    " sleeveEnabled=" + FindButton("SleeveBloomButton").interactable +
                    " pending=" + (_presenter.InteractionState.Pending != null);
                if (view?.Own?.Decision != null && !string.IsNullOrEmpty(view.Own.Cheat?.WindowId) && view.Board.CurrentSeat != view.Identity.Seat &&
                    FindButton("SleeveBloomButton").interactable)
                {
                    _receiptMark = _receipts.Count;
                    RaycastClick(FindButton("SleeveBloomButton").gameObject);
                    activated = true;
                    break;
                }
                if (view?.Own?.Decision != null && view.Board.CurrentSeat == view.Identity.Seat &&
                    (view.Board.Phase == PlayerGamePhase.CheatWindow || view.Board.Phase == PlayerGamePhase.Discard))
                {
                    uint tile = ConfirmedInHandDiscardCandidate(view, view.Own.DrawnTileId ?? view.Own.ClosedTiles[0]);
                    int slot = v3.CurrentState!.HandTileIds.IndexOf(tile);
                    if (slot < 0 && v3.CurrentState.DrawnTileId == tile) slot = v3.CurrentState.Hand.Count;
                    Assert.GreaterOrEqual(slot, 0);
                    var button = v3.GetOwnSlotButton(slot)!;
                    RaycastClick(button.gameObject);
                    yield return null;
                    RaycastClick(FindButton("DiscardButton").gameObject);
                    yield return null;
                }
                yield return null;
            }
            Assert.IsTrue(activated, "Real host must expose a legal off-turn sleeve window: " + windowDiagnostic);
            yield return WaitReceipt(CommandKind.SubmitSleeveBloomOffTurn, 15f);
            Assert.IsTrue(_waitOk, "off-turn activation receipt"); Assert.AreEqual("APPLIED", _lastReceipt!.Status);
            yield return WaitView(v => v.Own?.Cheat?.OffTurnSleeveBloom?.SecondTileId != null, 15f);
            Assert.IsTrue(_waitOk, "off-turn private candidate offer");
            uint reserved = _presenter.LatestView!.Own!.Cheat!.OffTurnSleeveBloom!.SecondTileId!.Value;
            Assert.IsFalse(_presenter.LatestView.Own.ClosedTiles.Contains(reserved));
            Assert.IsFalse(_presenter.LatestView.Own.DrawnTileId == reserved);
            var sleeveTracks = new HashSet<V3MotionPlan>();
            var ordinaryTracks = new HashSet<V3MotionPlan>();
            var choiceOrder = new List<string>();
            bool reservationObserved = false;
            bool choiceReceiptObserved = false;
            void ObserveTracks()
            {
                for (int i = 0; i < v3.ActiveMotionCount; i++)
                {
                    var motion = v3.GetActiveMotion(i);
                    if (motion.TileId != reserved) continue;
                    if (motion.Kind == V3MotionKind.SleeveDraw) sleeveTracks.Add(motion);
                    if (motion.Kind == V3MotionKind.Draw) ordinaryTracks.Add(motion);
                }
            }
            EventHandler<SessionViewState> observePublication = (_, __) =>
            {
                ObserveTracks();
                if (!reservationObserved && _presenter.LatestView?.Own?.Cheat?.SleeveBloomReservation?.TileId == reserved)
                { reservationObserved = true; choiceOrder.Add("reservation-projection"); }
            };
            EventHandler<TableReceiptResolvedEventArgs> observeChoiceReceipt = (_, args) =>
            {
                if (!choiceReceiptObserved && args.Command.Kind == CommandKind.SubmitSleeveBloomOffTurnChoice &&
                    args.Resolution.ReceiptStatus == ReceiptStatus.Applied)
                { choiceReceiptObserved = true; choiceOrder.Add("applied-receipt"); }
            };
            _coordinator!.Changed += observePublication;
            _coordinator.ReceiptResolved += observeChoiceReceipt;
            RaycastClick(FindButton("SleeveBloomButton").gameObject);
            yield return null;
            _receiptMark = _receipts.Count;
            GameObject? candidateCard = GameObject.Find("V3SleevePreviewCard_1");
            Assert.IsNotNull(candidateCard, "Authorized V3 candidate card must be visible.");
            RaycastClick(candidateCard!);
            yield return WaitReceipt(CommandKind.SubmitSleeveBloomOffTurnChoice, 15f);
            Assert.IsTrue(_waitOk, "off-turn choice receipt"); Assert.AreEqual("APPLIED", _lastReceipt!.Status);
            yield return WaitView(v => v.Own?.Cheat?.SleeveBloomReservation?.TileId == reserved, 15f);
            Assert.IsTrue(_waitOk, "authority confirms reservation");
            Assert.IsFalse(_presenter.LatestView!.Own!.ClosedTiles.Contains(reserved));
            Assert.IsFalse(_presenter.LatestView.Own.DrawnTileId == reserved);
            Assert.IsTrue(reservationObserved && choiceReceiptObserved, "Both the actual reservation projection and choice receipt must be observed.");
            TestContext.WriteLine("Off-turn choice arrival order: " + string.Join(" -> ", choiceOrder));
            ObserveTracks();
            Assert.AreEqual(0, sleeveTracks.Count, "Reservation must not start delivery before the ordinary draw.");
            Assert.AreEqual(0, ordinaryTracks.Count, "Reservation must not start an ordinary draw early.");
            deadline = Time.realtimeSinceStartup + 90f;
            bool delivered = false;
            while (Time.realtimeSinceStartup < deadline)
            {
                ObserveTracks();
                var view = _presenter.LatestView;
                if (view?.Own?.DrawnTileId == reserved && view.Own.Cheat?.SleeveBloomReservation == null && view.Own.Decision != null)
                { delivered = true; break; }
                if (view?.Own?.Cheat?.SleeveBloomReservation != null)
                {
                    Assert.IsFalse(view.Own.ClosedTiles.Contains(reserved), "Reservation cannot enter the hand early.");
                    Assert.IsFalse(view.Own.DrawnTileId == reserved);
                }
                if (view?.Own?.Decision != null && view.Own.Decision.Candidates.Any(a => a.Action == PlayerActionKind.Pass) &&
                    FindButton("PassButton").interactable)
                {
                    yield return null; // The freshly opened response control is laid out on the next rendered frame.
                    var current = _presenter.LatestView;
                    if (current?.Own?.Decision != null && current.Own.Decision.Candidates.Any(a => a.Action == PlayerActionKind.Pass))
                        RaycastClick(FindButton("PassButton").gameObject);
                    yield return null;
                }
                yield return null;
            }
            Assert.IsTrue(delivered, "The next authorized ordinary draw delivers the reservation.");
            Assert.AreEqual(1, sleeveTracks.Count, "Delivery has exactly one sleeve motion instance.");
            Assert.AreEqual(0, ordinaryTracks.Count, "Delivery must not also play the ordinary draw motion.");
            if (selectReserved)
            {
                var deliveredView = _presenter.LatestView!;
                Assert.IsTrue(deliveredView.Own!.DrawnTileId == reserved, "The delivered entity must still be the selected reservation.");
                Assert.IsTrue(deliveredView.Own.Decision!.Candidates.Any(a => a.Action == PlayerActionKind.DiscardTile && a.TileIds.Contains(reserved)),
                    "The reserved entity itself must be an authorized discard, without a fallback.");
                bool reachableDuringFlight = false;
                bool firstFlightSample = true;
                float flightDeadline = Time.realtimeSinceStartup + 1f;
                while (Time.realtimeSinceStartup < flightDeadline && v3.ActiveMotionCount > 0)
                {
                    ObserveTracks();
                    reachableDuringFlight |= InspectReservedFlight(v3, reserved, firstFlightSample);
                    firstFlightSample = false;
                    if (reachableDuringFlight) break;
                    yield return null;
                }
                Assert.IsTrue(reachableDuringFlight, "A visible, unobscured part of the moving reserved entity must have the foremost hit before landing.");
                while (v3.ActiveMotionCount > 0 && Time.realtimeSinceStartup < flightDeadline)
                { ObserveTracks(); yield return null; }
                Assert.AreEqual(0, v3.ActiveMotionCount, "The same authorized entity must reach its static hand slot.");
            }
            yield return null; // Let Unity lay out the newly projected hit rectangles for this frame.
            ObserveTracks();
            var after = _presenter.LatestView!;
            uint later = selectReserved ? reserved : ConfirmedInHandDiscardCandidate(after, after.Own!.ClosedTiles[0]);
            if (selectReserved) Assert.IsTrue(after.Own!.DrawnTileId == reserved && after.Own.Decision!.Candidates.Any(
                a => a.Action == PlayerActionKind.DiscardTile && a.TileIds.Contains(reserved)), "The actual reserved entity remains legal at input.");
            int laterSlot;
            if (selectReserved)
            {
                Assert.IsTrue(v3.CurrentState!.DrawnTileId == reserved, "The actual reserved entity occupies the V3 drawn slot.");
                Assert.IsFalse(v3.CurrentState.HandTileIds.Contains(reserved), "The reserved entity must not also occupy a closed-hand slot.");
                laterSlot = v3.CurrentState.Hand.Count;
            }
            else
            {
                laterSlot = v3.CurrentState!.HandTileIds.IndexOf(later);
                if (laterSlot < 0 && v3.CurrentState.DrawnTileId == later) laterSlot = v3.CurrentState.Hand.Count;
            }
            Assert.GreaterOrEqual(laterSlot, 0);
            var laterButton = v3.GetOwnSlotButton(laterSlot)!;
            RaycastClick(laterButton.gameObject);
            yield return null;
            _receiptMark = _receipts.Count;
            RaycastClick(FindButton("DiscardButton").gameObject);
            yield return WaitReceipt(CommandKind.SubmitAction, 15f);
            Assert.IsTrue(_waitOk, "subsequent legal discard receipt"); Assert.AreEqual("APPLIED", _lastReceipt!.Status);
            float afterAction = Time.realtimeSinceStartup + .5f;
            while (Time.realtimeSinceStartup < afterAction) { ObserveTracks(); yield return null; }
            _coordinator.Changed -= observePublication;
            _coordinator.ReceiptResolved -= observeChoiceReceipt;
            Assert.AreEqual(1, sleeveTracks.Count, "Subsequent operation must not replay the sleeve delivery.");
            Assert.AreEqual(0, ordinaryTracks.Count, "Subsequent operation must not replay an ordinary draw for the reservation.");
        }

        private static bool InspectReservedFlight(V3TableView view, uint reserved, bool logInitial)
        {
            const System.Reflection.BindingFlags flags = System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic;
            var scheduler = (V3MotionScheduler)typeof(V3TableView).GetField("_motions", flags)!.GetValue(view)!;
            V3MotionTrack track = scheduler.Tracks.Single(t => t.Plan.TileId == reserved && t.Plan.Kind == V3MotionKind.SleeveDraw);
            var board = view.Graphic!;
            var moving = view.transform.Find("V3MotionMesh").GetComponent<V3TableGraphic>();
            var nowField = typeof(V3TableGraphic).GetField("MotionNow", flags)!;
            long boardNow = (long)nowField.GetValue(board)!;
            long movingNow = (long)nowField.GetValue(moving)!;
            int slot = view.CurrentState!.Hand.Count;
            var outline = new Vector2[6];
            Assert.IsTrue(board.TryGetOwnTileOutlinePoints(slot, outline));
            Vector2 center = (outline[2] + outline[3] + outline[4] + outline[5]) / 4f;
            Rect rect = board.rectTransform.rect;
            Vector3 local = new Vector3(rect.xMin + center.x * rect.width / 1080f, rect.yMax - center.y * rect.height / 600f);
            Canvas canvas = board.GetComponentInParent<Canvas>();
            Camera? camera = canvas.renderMode == RenderMode.ScreenSpaceOverlay ? null : canvas.worldCamera;
            Vector2 screen = RectTransformUtility.WorldToScreenPoint(camera, board.rectTransform.TransformPoint(local));
            Canvas.ForceUpdateCanvases();
            var pointer = new PointerEventData(EventSystem.current) { position = screen };
            var hits = new List<RaycastResult>(); EventSystem.current.RaycastAll(pointer, hits);
            GameObject? target = view.GetOwnSlotObject(slot);
            GameObject? top = hits.Count == 0 ? null : hits[0].gameObject;
            bool isTarget = top != null && target != null && (top == target || top.transform.IsChildOf(target.transform));
            bool isSleeveButton = top != null && top.name == "SleeveBloomButton";
            bool isOwnSlot = top != null && top.name.StartsWith("V3OwnTileSlot_", StringComparison.Ordinal);
            if (logInitial) TestContext.WriteLine("Reserved flight initial: ageBoard=" + (boardNow - track.StartedMilliseconds) +
                "ms ageMesh=" + (movingNow - track.StartedMilliseconds) + "ms dynamicMesh=" + track.Sample(movingNow).DynamicOwnsTile +
                " targetTop=" + isTarget + " sleeveButtonTop=" + isSleeveButton + " ownSlotTop=" + isOwnSlot +
                " topHasButton=" + (top != null && top.GetComponent<Button>() != null) +
                " topInteractable=" + (top != null && top.GetComponent<Button>() != null && top.GetComponent<Button>().IsInteractable()) + " hits=" + hits.Count);
            Assert.AreEqual(movingNow, boardNow, "The hit polygon and visible moving mesh must use the same sample time.");
            Assert.IsTrue(track.Sample(movingNow).DynamicOwnsTile, "The test must inspect a real in-flight frame.");
            V3MotionPose pose = track.Sample(movingNow).Pose;
            var expected = new[] { pose.TopA, pose.TopB, pose.B, pose.C, pose.D, pose.A };
            for (int i = 0; i < expected.Length; i++)
                Assert.Less(Vector2.Distance(outline[i], new Vector2(expected[i].X, expected[i].Y)), .01f,
                    "Hit polygon and visible moving outline must share the same sampled pose.");
            Assert.IsFalse(moving.raycastTarget, "The animation mesh cannot intercept other controls.");
            if (isSleeveButton)
                Assert.IsTrue(top!.GetComponent<Button>().IsInteractable(), "The usable sleeve control retains priority where it overlaps the moving tile.");

            // The source is the real sleeve button. Its own hit must win where the two
            // overlap; search the visible face for an unoccluded point without changing
            // the canvas, hit filters, sample clock, or button priority.
            for (int y = 1; y <= 5; y++) for (int x = 1; x <= 5; x++)
            {
                float u = x / 6f, v = y / 6f;
                Vector2 point = Vector2.Lerp(Vector2.Lerp(outline[5], outline[2], u), Vector2.Lerp(outline[4], outline[3], u), v);
                Vector3 p = new Vector3(rect.xMin + point.x * rect.width / 1080f, rect.yMax - point.y * rect.height / 600f);
                Vector2 candidate = RectTransformUtility.WorldToScreenPoint(camera, board.rectTransform.TransformPoint(p));
                if (!board.IsPointInsideOwnTileScreenPoint(slot, candidate, camera)) continue;
                var candidatePointer = new PointerEventData(EventSystem.current) { position = candidate };
                var candidateHits = new List<RaycastResult>(); EventSystem.current.RaycastAll(candidatePointer, candidateHits);
                if (candidateHits.Count > 0 && target != null &&
                    (candidateHits[0].gameObject == target || candidateHits[0].gameObject.transform.IsChildOf(target.transform)))
                {
                    TestContext.WriteLine("Reserved flight: unobscured actual hit at " + (movingNow - track.StartedMilliseconds) + "ms.");
                    return true;
                }
            }
            return false;
        }

        // C04's existing legal deal has a dealer pair and a matching entity in seat two.
        // This policy sees only the acting computer's legal actions; it passes responses and
        // chooses that matching discard when offered, leaving all adjudication to LocalHost.
        private sealed class ControlledResponsePolicy : ILocalOrdinaryPolicy
        {
            public Task<LocalOrdinaryPolicyResult> ChooseOptionAsync(AiObservation observation, string? seatRequest,
                string? seatRequestError, CancellationToken cancellationToken)
            {
                for (int i = 0; i < observation.LegalActions.Count; i++)
                    if (observation.LegalActions[i].Kind == Mahjong.Domain.LegalActionKind.Pass)
                        return Task.FromResult(new LocalOrdinaryPolicyResult(i, false));
                for (int i = 0; i < observation.LegalActions.Count; i++)
                {
                    var option = observation.LegalActions[i];
                    if (option.Kind == Mahjong.Domain.LegalActionKind.Discard && option.Tile.HasValue && option.Tile.Value.TypeIndex == 0)
                        return Task.FromResult(new LocalOrdinaryPolicyResult(i, false));
                }
                for (int i = 0; i < observation.LegalActions.Count; i++)
                    if (observation.LegalActions[i].Kind == Mahjong.Domain.LegalActionKind.Discard)
                        return Task.FromResult(new LocalOrdinaryPolicyResult(i, false));
                return Task.FromResult(new LocalOrdinaryPolicyResult(0, false));
            }
        }

        // Only legal options of the acting seat are used. The established C04 deal
        // allows seat 1 to discard 2m and seat 2 to respond with a real chi.
        private sealed class ControlledOpponentChiPolicy : ILocalOrdinaryPolicy
        {
            public Task<LocalOrdinaryPolicyResult> ChooseOptionAsync(AiObservation observation, string? seatRequest,
                string? seatRequestError, CancellationToken cancellationToken)
            {
                for (int i = 0; i < observation.LegalActions.Count; i++)
                    if (observation.LegalActions[i].Seat == 2 && observation.LegalActions[i].Kind == Mahjong.Domain.LegalActionKind.Chi)
                        return Task.FromResult(new LocalOrdinaryPolicyResult(i, false));
                for (int i = 0; i < observation.LegalActions.Count; i++)
                {
                    var option = observation.LegalActions[i];
                    if (option.Seat == 1 && option.Kind == Mahjong.Domain.LegalActionKind.Discard && option.Tile.HasValue && option.Tile.Value.TypeIndex == 1)
                        return Task.FromResult(new LocalOrdinaryPolicyResult(i, false));
                }
                for (int i = 0; i < observation.LegalActions.Count; i++)
                    if (observation.LegalActions[i].Kind == Mahjong.Domain.LegalActionKind.Pass)
                        return Task.FromResult(new LocalOrdinaryPolicyResult(i, false));
                for (int i = 0; i < observation.LegalActions.Count; i++)
                    if (observation.LegalActions[i].Kind == Mahjong.Domain.LegalActionKind.Discard)
                        return Task.FromResult(new LocalOrdinaryPolicyResult(i, false));
                return Task.FromResult(new LocalOrdinaryPolicyResult(0, false));
            }
        }

        [UnityTest] public IEnumerator MatrixChi1() => RunControlledCallFrames(1, Mahjong.Domain.RoundMeldKind.Chi);
        [UnityTest] public IEnumerator MatrixChi2() => RunControlledCallFrames(2, Mahjong.Domain.RoundMeldKind.Chi);
        [UnityTest] public IEnumerator MatrixChi3() => RunControlledCallFrames(3, Mahjong.Domain.RoundMeldKind.Chi);
        [UnityTest] public IEnumerator MatrixPon1() => RunControlledCallFrames(1, Mahjong.Domain.RoundMeldKind.Pon);
        [UnityTest] public IEnumerator MatrixPon2() => RunControlledCallFrames(2, Mahjong.Domain.RoundMeldKind.Pon);
        [UnityTest] public IEnumerator MatrixPon3() => RunControlledCallFrames(3, Mahjong.Domain.RoundMeldKind.Pon);
        [UnityTest] public IEnumerator MatrixOpenKan1() => RunControlledCallFrames(1, Mahjong.Domain.RoundMeldKind.OpenKan);
        [UnityTest] public IEnumerator MatrixOpenKan2() => RunControlledCallFrames(2, Mahjong.Domain.RoundMeldKind.OpenKan);
        [UnityTest] public IEnumerator MatrixOpenKan3() => RunControlledCallFrames(3, Mahjong.Domain.RoundMeldKind.OpenKan);
        [UnityTest] public IEnumerator MatrixClosedKan1() => RunControlledCallFrames(1, Mahjong.Domain.RoundMeldKind.ClosedKan);
        [UnityTest] public IEnumerator MatrixClosedKan2() => RunControlledCallFrames(2, Mahjong.Domain.RoundMeldKind.ClosedKan);
        [UnityTest] public IEnumerator MatrixClosedKan3() => RunControlledCallFrames(3, Mahjong.Domain.RoundMeldKind.ClosedKan);
        [UnityTest] public IEnumerator MatrixAddedKan1() => RunControlledCallFrames(1, Mahjong.Domain.RoundMeldKind.AddedKan);
        [UnityTest] public IEnumerator MatrixAddedKan2() => RunControlledCallFrames(2, Mahjong.Domain.RoundMeldKind.AddedKan);
        [UnityTest] public IEnumerator MatrixAddedKan3() => RunControlledCallFrames(3, Mahjong.Domain.RoundMeldKind.AddedKan);

        private IEnumerator RunControlledCallFrames(int seat, Mahjong.Domain.RoundMeldKind kind)
        {
            if (Application.isBatchMode) Assert.Ignore("The matrix requires actual rendered frames.");
            Assert.That(Time.timeScale, Is.EqualTo(1f).Within(.001f), "Capture requires normal playback speed.");
            var policy = new V3ControlledCallPolicy(seat, kind, true); _matrixPolicy = policy;
            var observer = new V3ControlledCallObserver();
            IDisposable? gameViewScope = null;
            var scopeType = typeof(C04PlayerActionScenarioTests).GetNestedType("EditorGameViewScope", System.Reflection.BindingFlags.NonPublic)!;
            gameViewScope = (IDisposable)Activator.CreateInstance(scopeType, nonPublic: true)!; _captureGameViewScope = gameViewScope;
            yield return null;
            yield return OpenAsync(C04PlayerCheatScenario.AuthorizedThreeCheats, true, policy,
                paths => new V3ControlledCallChannelFactory(paths, seat, kind, policy, observer), preloadTable: true);
            yield return WaitView(v => v.Identity.IsPrivateAuthorized && v.Own?.Control != null, 30f);
            Assert.IsTrue(_waitOk);
            LocalLiteRunContext.Initialize(Path.Combine(_root, "lite-run"), "test", "test", "controlled-call-matrix");
            _presenter!.ConfigureLocalLitePresentation(true); _presenter.SetUseV3Table(true);
            UiInputLifecycle.Instance.OnResume(); UiInputLifecycle.Instance.OnFocusGained();
            scopeType.GetMethod("Focus")!.Invoke(gameViewScope, null);
            _presenter.ClearSmokeFocusSuspensionForInputOverride(); yield return null;
            float focusDeadline = Time.realtimeSinceStartup + 3f;
            float nextFocusRequest = Time.realtimeSinceStartup + .25f;
            while (!Application.isFocused && Time.realtimeSinceStartup < focusDeadline)
            {
                if (Time.realtimeSinceStartup >= nextFocusRequest)
                {
                    scopeType.GetMethod("Focus")!.Invoke(gameViewScope, null);
                    nextFocusRequest = Time.realtimeSinceStartup + .25f;
                }
                yield return null;
            }
            Assert.IsTrue(Application.isFocused, "The visible Game view must receive real focus before the controlled AI is released.");
            Assert.IsFalse(UiInputLifecycle.Instance.IsPaused, "Do not capture a lifecycle-suspended table.");
            Assert.IsFalse(_presenter.LatestView!.Paused, "The player session must be resumed before the controlled AI is released.");
            var view = _presenter.V3TableView!;
            int relative = PlayerTableV3Mapper.MapAbsoluteSeatToRelative(0, seat);
            var diagnostics = new List<(ulong seq, uint ordinal, int screen, string phase, string reason, int frame)>();
            Action<ulong, uint, int, string, string, int> onDiagnostic = (seq, ordinal, screen, phase, reason, frame) =>
                diagnostics.Add((seq, ordinal, screen, phase, reason, frame));
            view.PublicCallDiagnostic += onDiagnostic;
            var frames = new List<(Texture2D texture, int frame, long time)>();
            ulong eventSeq = 0, nextSeq = 0; uint eventOrdinal = 0, nextOrdinal = 0; int eventFrame = -1, nextFrame = -1;
            TableVisibleEvent? confirmedCall = null;
            long eventTime = 0, nextTime = 0;
            bool stop = false, overflow = false, stored = false; int auditedFrames = 0, ownershipFailures = 0, targetGroup = -1;
            var ownershipDetails = new List<string>();
            void OwnershipFailure(string reason) { ownershipFailures++; if (ownershipDetails.Count < 20) ownershipDetails.Add($"frame={Time.frameCount} {reason}"); }
            const System.Reflection.BindingFlags privateFields = System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic;
            var motionGraphic = (V3TableGraphic)typeof(V3TableView).GetField("_motionGraphic", privateFields)!.GetValue(view)!;
            var staticDraws = new List<V3PublicTileDraw>(); var motionDraws = new List<V3PublicTileDraw>();
            var claimFrames = new List<V3ClaimFrame>();
            var formationRows = new List<string> { "frame,slot,x,y,width,height,end_x,end_y,called_slot" };
            var flight = new List<(int frame, V3MotionPose pose)>();
            var anonymousFlight = new List<(V3AnonymousMotionSample sample, V3MotionPose pose)>();
            void RecordDraw(List<V3PublicTileDraw> sink, V3PublicTileDraw draw)
            {
                if (sink.Count > 0 && sink[0].Revision != draw.Revision) sink.Clear();
                sink.Add(draw);
            }
            view.Graphic!.PublicTileDrawn = draw => RecordDraw(staticDraws, draw);
            motionGraphic.PublicTileDrawn = draw => RecordDraw(motionDraws, draw);
            view.Graphic.SetVerticesDirty(); motionGraphic.SetVerticesDirty();
            var screenshot = Type.GetType("UnityEngine.ScreenCapture, UnityEngine.ScreenCaptureModule", true)!
                .GetMethod("CaptureScreenshotAsTexture", System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.Static, null, Type.EmptyTypes, null)!;
            bool Matches(TableVisibleEvent ev)
            {
                if (ev.Seat != seat) return false;
                if (kind == Mahjong.Domain.RoundMeldKind.Chi) return ev.Type == ProtocolEventType.ChiDeclared;
                if (kind == Mahjong.Domain.RoundMeldKind.Pon) return ev.Type == ProtocolEventType.PonDeclared;
                if (ev.Type != ProtocolEventType.KanDeclared) return false;
                ProtocolMeldType wanted = kind == Mahjong.Domain.RoundMeldKind.OpenKan ? ProtocolMeldType.OpenKan :
                    kind == Mahjong.Domain.RoundMeldKind.ClosedKan ? ProtocolMeldType.ClosedKan : ProtocolMeldType.AddedKan;
                return ev.Payload.KanType == wanted;
            }
            EventHandler<SessionViewState> onChanged = (_, state) =>
            {
                foreach (var ev in state.VisibleEventBatch.PlayableEvents)
                {
                    if (eventSeq == 0 && Matches(ev)) { confirmedCall = ev; eventSeq = ev.EventSeq; eventOrdinal = ev.EventOrdinal; eventFrame = Time.frameCount; eventTime = (long)(Time.realtimeSinceStartupAsDouble * 1000.0); }
                    else if (eventSeq != 0 && ev.Type == ProtocolEventType.TileDiscarded && ev.Seat == seat && ev.EventSeq > eventSeq)
                    { nextSeq = ev.EventSeq; nextOrdinal = ev.EventOrdinal; nextFrame = Time.frameCount; nextTime = (long)(Time.realtimeSinceStartupAsDouble * 1000.0); }
                }
            };
            IEnumerator RecordFrames()
            {
                while (!stop)
                {
                    yield return new WaitForEndOfFrame();
                    if (stop) yield break;
                    if (eventSeq == 0 && frames.Count >= 8) { UnityEngine.Object.Destroy(frames[0].texture); frames.RemoveAt(0); claimFrames.RemoveAt(0); }
                    if (eventSeq != 0 && frames.Count >= 180) { overflow = true; yield break; }
                    frames.Add(((Texture2D)screenshot.Invoke(null, null)!, Time.frameCount, (long)(Time.realtimeSinceStartupAsDouble * 1000.0)));
                    var emitted = staticDraws.Where(d => d.Revision == view.Graphic.PublicDrawRevision)
                        .Concat(motionDraws.Where(d => d.Revision == motionGraphic.PublicDrawRevision))
                        .Select(d => new V3ClaimDraw(d.Entity, d.Seat, d.Group, d.Moving, d.Sequence, d.Ordinal,
                            (d.Pose.A.X + d.Pose.C.X) * .5f, (d.Pose.A.Y + d.Pose.C.Y) * .5f, d.Slot)).ToArray();
                    claimFrames.Add(new V3ClaimFrame(Time.frameCount, emitted));
                    if (eventSeq == 0 || view.CurrentState == null) continue;
                    var drawnMotion = motionDraws.Where(d => d.Revision == motionGraphic.PublicDrawRevision && d.Moving &&
                        d.Sequence == eventSeq && d.Ordinal == eventOrdinal && d.Seat == relative).ToArray();
                    if (drawnMotion.Length > 0)
                    {
                        if (drawnMotion.Select(d => d.Group).Distinct().Count() != 1) OwnershipFailure("multiple-motion-groups");
                        else if (targetGroup < 0) targetGroup = drawnMotion[0].Group;
                        else if (targetGroup != drawnMotion[0].Group) OwnershipFailure("motion-group-changed");
                        foreach (var drawn in drawnMotion)
                        {
                            flight.Add((Time.frameCount, drawn.Pose));
                            if (kind == Mahjong.Domain.RoundMeldKind.ClosedKan && drawn.Back && !drawn.Entity.HasValue &&
                                drawn.Group == targetGroup && drawn.Slot >= 0 && drawn.Slot < 4)
                                anonymousFlight.Add((new V3AnonymousMotionSample(Time.frameCount, drawn.Slot,
                                    (drawn.Pose.A.X + drawn.Pose.C.X) * .5f, (drawn.Pose.A.Y + drawn.Pose.C.Y) * .5f), drawn.Pose));
                        }
                    }
                    if (targetGroup < 0 || targetGroup >= view.CurrentState.Public[relative].Groups.Count) continue;
                    var group = view.CurrentState.Public[relative].Groups[targetGroup];
                    if (kind != Mahjong.Domain.RoundMeldKind.AddedKan)
                    {
                        foreach (var tile in drawnMotion)
                        {
                            if (tile.Slot == group.Called || !view.Graphic.TryMeldFace(relative, targetGroup, tile.Slot, out V3MotionPose target)) continue;
                            float minX = Mathf.Min(tile.Pose.A.X, tile.Pose.B.X, tile.Pose.C.X, tile.Pose.D.X), maxX = Mathf.Max(tile.Pose.A.X, tile.Pose.B.X, tile.Pose.C.X, tile.Pose.D.X);
                            float minY = Mathf.Min(tile.Pose.A.Y, tile.Pose.B.Y, tile.Pose.C.Y, tile.Pose.D.Y), maxY = Mathf.Max(tile.Pose.A.Y, tile.Pose.B.Y, tile.Pose.C.Y, tile.Pose.D.Y);
                            formationRows.Add(string.Format(System.Globalization.CultureInfo.InvariantCulture, "{0},{1},{2:F3},{3:F3},{4:F3},{5:F3},{6:F3},{7:F3},{8}",
                                Time.frameCount, tile.Slot, (tile.Pose.A.X + tile.Pose.C.X) * .5f, (tile.Pose.A.Y + tile.Pose.C.Y) * .5f,
                                maxX - minX, maxY - minY, (target.A.X + target.C.X) * .5f, (target.A.Y + target.C.Y) * .5f, group.Called));
                        }
                    }
                    var drawnStatic = staticDraws.Where(d => d.Revision == view.Graphic.PublicDrawRevision && !d.Moving &&
                        d.Seat == relative && d.Group == targetGroup).ToArray();
                    int expected = kind == Mahjong.Domain.RoundMeldKind.Chi || kind == Mahjong.Domain.RoundMeldKind.Pon ? 3 : 4;
                    var relevant = drawnStatic.Concat(drawnMotion).ToArray();
                    for (int slot = 0; slot < expected; slot++)
                    {
                        var copies = relevant.Where(d => d.Slot == slot).ToArray();
                        if (copies.Length != 1) { OwnershipFailure($"slot={slot} copies={copies.Length}"); continue; }
                        var tile = copies[0];
                        if (kind == Mahjong.Domain.RoundMeldKind.ClosedKan && (!tile.Back || tile.Entity.HasValue)) OwnershipFailure($"slot={slot} closed-kan-not-anonymous");
                        if (kind != Mahjong.Domain.RoundMeldKind.ClosedKan)
                        {
                            uint? expectedEntity = slot < group.TileIds.Length ? group.TileIds[slot] : group.AddedTileId;
                            if (tile.Back || !expectedEntity.HasValue || tile.Entity != expectedEntity) OwnershipFailure($"slot={slot} entity-or-face-mismatch");
                        }
                        float left = Mathf.Min(tile.Pose.A.X, tile.Pose.B.X, tile.Pose.C.X, tile.Pose.D.X);
                        float right = Mathf.Max(tile.Pose.A.X, tile.Pose.B.X, tile.Pose.C.X, tile.Pose.D.X);
                        float top = Mathf.Min(tile.Pose.A.Y, tile.Pose.B.Y, tile.Pose.C.Y, tile.Pose.D.Y);
                        float bottom = Mathf.Max(tile.Pose.A.Y, tile.Pose.B.Y, tile.Pose.C.Y, tile.Pose.D.Y);
                        if (Mathf.Min(1080f, right) - Mathf.Max(0f, left) <= 1f || Mathf.Min(600f, bottom) - Mathf.Max(0f, top) <= 1f) OwnershipFailure($"slot={slot} clipped bounds={left:F2}/{right:F2}/{top:F2}/{bottom:F2}");
                    }
                    if (kind == Mahjong.Domain.RoundMeldKind.AddedKan &&
                        (drawnStatic.Count(d => d.Slot < 3) != 3 || drawnStatic.Count(d => d.Slot == group.Called && d.Sideways) != 1)) OwnershipFailure("added-kan-original-pon");
                    auditedFrames++;
                }
            }
            _coordinator!.Changed += onChanged;
            Coroutine recording = _presenter.StartCoroutine(RecordFrames());
            try
            {
                yield return new WaitForEndOfFrame(); policy.Release();
                float deadline = Time.realtimeSinceStartup + 75f; string? lastDecision = null; int tailFrame = -1;
                while (Time.realtimeSinceStartup < deadline && (eventSeq == 0 || nextSeq == 0 ||
                    !diagnostics.Any(d => d.seq == eventSeq && d.ordinal == eventOrdinal && d.screen == relative && d.phase == "completed")))
                {
                    if (tailFrame < 0 && eventSeq != 0 && diagnostics.Any(d => d.seq == eventSeq && d.ordinal == eventOrdinal && d.screen == relative && d.phase == "completed"))
                        tailFrame = Time.frameCount + 2;
                    if (tailFrame >= 0 && Time.frameCount > tailFrame) stop = true;
                    var own = _presenter.LatestView?.Own;
                    if (_presenter.InteractionState.Pending == null && own?.Decision != null && own.Decision.DecisionId != lastDecision)
                    {
                        if (own.Decision.Candidates.Any(a => a.Action == PlayerActionKind.Pass))
                        {
                            string decisionId = own.Decision.DecisionId;
                            // Let the just-activated graphic reach the next rendered layout;
                            // recheck authority before issuing a real raycast click.
                            yield return null;
                            if (_presenter.InteractionState.Pending != null || _presenter.LatestView?.Own?.Decision?.DecisionId != decisionId ||
                                !_presenter.LatestView.Own.Decision.Candidates.Any(a => a.Action == PlayerActionKind.Pass)) continue;
                            var pass = FindButton("PassButton");
                            if (pass.gameObject.activeInHierarchy && pass.interactable)
                            {
                                ulong version = _presenter.LatestView!.Identity.StateVersion;
                                _receiptMark = _receipts.Count; RaycastClick(pass.gameObject); lastDecision = own.Decision.DecisionId;
                                yield return WaitReceipt(CommandKind.SubmitAction, 15f);
                                Assert.IsTrue(_waitOk);
                                if (_lastReceipt!.Status == "REJECTED" && _lastReceipt.Reason == "STALE_STATE_VERSION")
                                { yield return WaitView(v => v.Identity.StateVersion > version, 4f); Assert.IsTrue(_waitOk); lastDecision = null; }
                                else Assert.AreEqual("APPLIED", _lastReceipt.Status, _lastReceipt.Reason);
                            }
                        }
                        else if (own.Decision.Candidates.Any(a => a.Action == PlayerActionKind.DiscardTile))
                        {
                            uint preferred = kind != Mahjong.Domain.RoundMeldKind.ClosedKan && V3ControlledCallFixtures.SourceSeat(seat, kind) == 0 && eventSeq == 0
                                ? (uint)Mahjong.Domain.TileId.FromTypeIndex(4, 3).Value : uint.MaxValue;
                            uint id = ConfirmedInHandDiscardCandidate(_presenter.LatestView!, preferred);
                            if (preferred != uint.MaxValue)
                                Assert.AreEqual(preferred, id, "The human source must discard the fixture's legal target tile.");
                            int slot = view.CurrentState!.HandTileIds.IndexOf(id);
                            if (slot < 0 && view.CurrentState.DrawnTileId == id) slot = view.CurrentState.Hand.Count;
                            Assert.GreaterOrEqual(slot, 0);
                            ulong version = _presenter.LatestView!.Identity.StateVersion;
                            var button = view.GetOwnSlotButton(slot)!; RaycastClick(button.gameObject); yield return null;
                            _receiptMark = _receipts.Count; RaycastClick(button.gameObject); lastDecision = own.Decision.DecisionId;
                            yield return WaitReceipt(CommandKind.SubmitAction, 15f);
                            Assert.IsTrue(_waitOk);
                            if (_lastReceipt!.Status == "REJECTED" && _lastReceipt.Reason == "STALE_STATE_VERSION")
                            { yield return WaitView(v => v.Identity.StateVersion > version, 4f); Assert.IsTrue(_waitOk); lastDecision = null; }
                            else Assert.AreEqual("APPLIED", _lastReceipt.Status, _lastReceipt.Reason);
                        }
                    }
                    yield return null;
                }
                Assert.AreNotEqual(0ul, eventSeq, "A target public event must come from the real LocalHost stream. AI decisions: " +
                    string.Join("|", observer.Records.Take(30).Select(r => $"seat={r.Seat},reason={r.ReasonCode}," +
                        (r.Detail == "Accepted:Chi" || r.Detail == "Accepted:Pon" || r.Detail == "Accepted:Kan" ||
                         r.Detail == "Accepted:Discard" || r.Detail == "Accepted:Pass" ? r.Detail : string.Empty))));
                Assert.AreNotEqual(0ul, nextSeq, "The same AI must later make a legal discard.");
                string accepted = kind == Mahjong.Domain.RoundMeldKind.Chi ? "Accepted:Chi" : kind == Mahjong.Domain.RoundMeldKind.Pon ? "Accepted:Pon" : "Accepted:Kan";
                Assert.IsTrue(observer.Records.Any(r => r.Seat == seat && r.ReasonCode == "ORDINARY_FORCED_APPLIED" && r.Detail == accepted));
                foreach (string phase in new[] { "planned", "started", "first-mesh", "completed", "declaration-started" })
                    Assert.AreEqual(1, diagnostics.Count(d => d.seq == eventSeq && d.ordinal == eventOrdinal && d.screen == relative && d.phase == phase), phase);
                Assert.IsFalse(diagnostics.Any(d => d.seq == eventSeq && d.ordinal == eventOrdinal && d.phase == "interrupted"));
                int first = diagnostics.Single(d => d.seq == eventSeq && d.ordinal == eventOrdinal && d.phase == "first-mesh").frame;
                int done = diagnostics.Single(d => d.seq == eventSeq && d.ordinal == eventOrdinal && d.phase == "completed").frame;
                while (!stop && !overflow && Time.realtimeSinceStartup < deadline &&
                    (claimFrames.Count == 0 || claimFrames[claimFrames.Count - 1].Number < done + 2))
                    yield return null;
                stop = true;
                Assert.IsNotEmpty(claimFrames);
                int capturedTail = claimFrames[claimFrames.Count - 1].Number;
                Assert.GreaterOrEqual(capturedTail, done + 2, "Two rendered tail frames after completion are required.");
                if (kind == Mahjong.Domain.RoundMeldKind.Chi || kind == Mahjong.Domain.RoundMeldKind.Pon || kind == Mahjong.Domain.RoundMeldKind.OpenKan)
                {
                    var callerState = _presenter.LatestView!.Seat(seat)!;
                    Assert.That(targetGroup, Is.InRange(0, callerState.Melds.Count - 1));
                    var meld = callerState.Melds[targetGroup];
                    Assert.IsTrue(meld.CalledTileId.HasValue && meld.FromSeat >= 0 && meld.FromSeat < 4);
                    Assert.IsNotNull(confirmedCall);
                    Assert.IsTrue(confirmedCall!.TileIds.Count > 0 && confirmedCall.TileIds.All(id => meld.TileIds.Contains(id)),
                        "The target group must match the confirmed public event entities.");
                    if (kind != Mahjong.Domain.RoundMeldKind.OpenKan)
                        Assert.AreEqual(meld.FromSeat, confirmedCall.Payload.FromSeat, "The public source must match the meld.");
                    uint claimed = meld.CalledTileId!.Value;
                    int source = PlayerTableV3Mapper.MapAbsoluteSeatToRelative(0, meld.FromSeat);
                    string? failure = V3ClaimFrameAudit.Check(claimFrames, claimed, source, relative, targetGroup,
                        eventSeq, eventOrdinal, eventFrame, done + 1, 10f, 45f);
                    Assert.IsNull(failure, "Claimed entity ownership/continuity: " + failure);
                    flight.Clear();
                    foreach (var frame in claimFrames)
                        foreach (var draw in frame.Draws.Where(d => d.Entity == claimed && d.Moving && d.Seat == relative &&
                            d.Group == targetGroup && d.Sequence == eventSeq && d.Ordinal == eventOrdinal))
                        {
                            var point = new V3MotionPoint(draw.X, draw.Y);
                            flight.Add((frame.Number, new V3MotionPose(point, point, point, point)));
                        }
                }
                else if (kind == Mahjong.Domain.RoundMeldKind.ClosedKan)
                {
                    var samples = anonymousFlight.Select(item => item.sample).ToArray();
                    Assert.IsTrue(V3ClaimFrameAudit.FindAnonymousMovement(samples, 10f, out int a, out int b),
                        "The same anonymous back must move across distinct rendered frames.");
                    flight.Clear();
                    flight.Add((samples[a].Frame, anonymousFlight[a].pose));
                    flight.Add((samples[b].Frame, anonymousFlight[b].pose));
                }
                Assert.IsFalse(overflow); Assert.IsTrue(frames.Any(f => f.frame < eventFrame), "Capture must precede the committed event.");
                Assert.Greater(auditedFrames, 0, "At least one actual rendered frame must be audited.");
                Assert.AreEqual(0, ownershipFailures, "Every public entity or anonymous placeholder must have one static or moving owner. " + string.Join("|", ownershipDetails));
                Assert.GreaterOrEqual(flight.Count, 2, "At least two actually drawn target motion frames are required.");
                float displacement = 0f; int furthest = -1;
                for (int i = 1; i < flight.Count; i++)
                {
                    float distance = Vector2.Distance(new Vector2(flight[0].pose.A.X, flight[0].pose.A.Y), new Vector2(flight[i].pose.A.X, flight[i].pose.A.Y));
                    if (distance > displacement) { displacement = distance; furthest = i; }
                }
                Assert.Greater(displacement, 10f, "The rendered target must have visible displacement.");
                var firstShot = frames.Single(f => f.frame == flight[0].frame).texture;
                var lastShot = frames.Single(f => f.frame == flight[furthest].frame).texture;
                var rect = view.Graphic!.rectTransform.rect;
                var canvas = view.Graphic.GetComponentInParent<Canvas>();
                Camera? camera = canvas.renderMode == RenderMode.ScreenSpaceOverlay ? null : canvas.worldCamera;
                Vector2 ScreenCenter(V3MotionPose pose)
                {
                    float x = (pose.A.X + pose.C.X) * .5f, y = (pose.A.Y + pose.C.Y) * .5f;
                    return RectTransformUtility.WorldToScreenPoint(camera, view.Graphic.rectTransform.TransformPoint(
                        new Vector3(rect.xMin + x * rect.width / 1080f, rect.yMax - y * rect.height / 600f)));
                }
                float pixelDifference = 0f;
                foreach (Vector2 point in new[] { ScreenCenter(flight[0].pose), ScreenCenter(flight[furthest].pose) })
                    for (int y = -2; y <= 2; y++) for (int x = -2; x <= 2; x++)
                    {
                        int px = Mathf.Clamp(Mathf.RoundToInt(point.x) + x, 0, firstShot.width - 1);
                        int py = Mathf.Clamp(Mathf.RoundToInt(point.y) + y, 0, firstShot.height - 1);
                        Color a = firstShot.GetPixel(px, py), b = lastShot.GetPixel(px, py);
                        pixelDifference += Mathf.Abs(a.r - b.r) + Mathf.Abs(a.g - b.g) + Mathf.Abs(a.b - b.b);
                    }
                Assert.Greater(pixelDifference, 1f, "Target motion must change captured screen pixels in its own region.");
                Assert.IsTrue(frames.Any(f => f.frame == first)); Assert.IsTrue(frames.Any(f => f.frame > first && f.frame < done));
                Assert.IsTrue(frames.Any(f => f.frame >= done));
                for (int i = 1; i < frames.Count; i++) { Assert.AreEqual(frames[i - 1].frame + 1, frames[i].frame); Assert.GreaterOrEqual(frames[i].time, frames[i - 1].time); }
                string directory = Path.Combine(CaptureOutputRoot(), $"matrix-{seat}-{kind}-" + Guid.NewGuid().ToString("N"));
                Directory.CreateDirectory(directory);
                var rows = new List<string> { "frame,monotonic_ms,width,height,seat,kind,event_seq,ordinal,event_frame,event_ms,phases,first_mesh_frame,completed_frame,captured_tail_frame,next_seq,next_ordinal,next_frame,next_ms" };
                foreach (var frame in frames)
                {
                    File.WriteAllBytes(Path.Combine(directory, frame.frame.ToString("D6") + ".png"), ImageConversion.EncodeToPNG(frame.texture));
                    string phases = string.Join("|", diagnostics.Where(d => d.seq == eventSeq && d.ordinal == eventOrdinal && d.screen == relative && d.frame == frame.frame).Select(d => d.phase));
                    rows.Add($"{frame.frame},{frame.time},{frame.texture.width},{frame.texture.height},{seat},{kind},{eventSeq},{eventOrdinal},{eventFrame},{eventTime},{phases},{first},{done},{capturedTail},{nextSeq},{nextOrdinal},{nextFrame},{nextTime}");
                }
                File.WriteAllLines(Path.Combine(directory, "frames.csv"), rows);
                File.WriteAllLines(Path.Combine(directory, "public-draws.csv"), ClaimDrawRows(claimFrames));
                File.WriteAllLines(Path.Combine(directory, "formation.csv"), formationRows);
                File.WriteAllLines(Path.Combine(directory, "diagnostics.csv"), diagnostics.Select(d => $"{d.frame},{d.seq},{d.ordinal},{d.screen},{d.phase},{d.reason}"));
                stored = true;
            }
            finally
            {
                stop = true; policy.Release(); _presenter.StopCoroutine(recording);
                _coordinator.Changed -= onChanged; view.PublicCallDiagnostic -= onDiagnostic;
                view.Graphic!.PublicTileDrawn = null; motionGraphic.PublicTileDrawn = null;
                if (!stored && frames.Count > 0)
                {
                    try
                    {
                        string failed = Path.Combine(CaptureOutputRoot(), $"matrix-{seat}-{kind}-failure-" + Guid.NewGuid().ToString("N"));
                        Directory.CreateDirectory(failed);
                        int completed = diagnostics.Where(d => d.seq == eventSeq && d.ordinal == eventOrdinal && d.screen == relative && d.phase == "completed").Select(d => d.frame).DefaultIfEmpty(-1).First();
                        int tail = claimFrames.Count == 0 ? -1 : claimFrames[claimFrames.Count - 1].Number;
                        var rows = new List<string> { "frame,monotonic_ms,event_seq,event_ordinal,completed_frame,captured_tail_frame" };
                        foreach (var frame in frames) { File.WriteAllBytes(Path.Combine(failed, frame.frame.ToString("D6") + ".png"), ImageConversion.EncodeToPNG(frame.texture)); rows.Add($"{frame.frame},{frame.time},{eventSeq},{eventOrdinal},{completed},{tail}"); }
                        File.WriteAllLines(Path.Combine(failed, "frames.csv"), rows);
                        File.WriteAllLines(Path.Combine(failed, "public-draws.csv"), ClaimDrawRows(claimFrames));
                        File.WriteAllLines(Path.Combine(failed, "formation.csv"), formationRows);
                        File.WriteAllLines(Path.Combine(failed, "diagnostics.csv"), diagnostics.Select(d => $"{d.frame},{d.seq},{d.ordinal},{d.screen},{d.phase},{d.reason}"));
                    }
                    catch (Exception exception) { TestContext.WriteLine("Failure frame preservation: " + exception.GetType().Name); }
                }
                foreach (var frame in frames) UnityEngine.Object.Destroy(frame.texture);
                LocalLiteRunContext.ResetForTest(); gameViewScope?.Dispose(); _captureGameViewScope = null; _matrixPolicy = null;
            }
        }

        private static IEnumerable<string> ClaimDrawRows(IEnumerable<V3ClaimFrame> frames)
        {
            yield return "frame,entity,seat,group,slot,moving,seq,ordinal,x,y";
            foreach (var frame in frames)
                foreach (var draw in frame.Draws)
                    yield return string.Format(System.Globalization.CultureInfo.InvariantCulture,
                        "{0},{1},{2},{3},{4},{5},{6},{7},{8:F3},{9:F3}", frame.Number,
                        draw.Entity.HasValue ? draw.Entity.Value.ToString(System.Globalization.CultureInfo.InvariantCulture) : "anonymous",
                        draw.Seat, draw.Group, draw.Slot, draw.Moving, draw.Sequence, draw.Ordinal, draw.X, draw.Y);
        }

        [UnityTest]
        public IEnumerator RealLocalHostOpponentChiReachesPresenterAndMotionMesh()
        {
            IDisposable? gameViewScope = null;
            if (!Application.isBatchMode)
            {
                var scopeType = typeof(C04PlayerActionScenarioTests).GetNestedType("EditorGameViewScope", System.Reflection.BindingFlags.NonPublic)!;
                gameViewScope = (IDisposable)Activator.CreateInstance(scopeType, nonPublic: true)!; _captureGameViewScope = gameViewScope;
                yield return null;
            }
            var normalTimingPolicy = new ControlledOpponentChiPolicy();
            yield return OpenAsync(C04PlayerCheatScenario.AuthorizedThreeCheats, true, normalTimingPolicy,
                paths => new V3NormalTimingChiChannelFactory(paths, normalTimingPolicy), preloadTable: true);
            yield return WaitView(v => v.Identity.IsPrivateAuthorized && v.Own?.Decision != null, 30f);
            Assert.IsTrue(_waitOk);
            LocalLiteRunContext.Initialize(Path.Combine(_root, "lite-run"), "test", "test", "controlled-localhost-capture");
            _presenter!.ConfigureLocalLitePresentation(true); _presenter.SetUseV3Table(true);
            UiInputLifecycle.Instance.OnResume(); UiInputLifecycle.Instance.OnFocusGained();
            _presenter.ClearSmokeFocusSuspensionForInputOverride(); yield return null;
            if (gameViewScope != null)
            {
                var focusMethod = gameViewScope.GetType().GetMethod("Focus")!;
                float focusDeadline = Time.realtimeSinceStartup + 3f, nextFocus = 0f;
                while (!Application.isFocused && Time.realtimeSinceStartup < focusDeadline)
                {
                    if (Time.realtimeSinceStartup >= nextFocus) { focusMethod.Invoke(gameViewScope, null); nextFocus = Time.realtimeSinceStartup + .25f; }
                    yield return null;
                }
                Assert.IsTrue(Application.isFocused, "The actual Game window must have focus before the player's discard.");
            }
            var v3 = _presenter.V3TableView!;
            var publicFacts = new List<(ulong seq, uint ordinal, int seat, int tracks, int mesh, int frame, long started)>();
            var diagnostics = new List<(ulong seq, uint ordinal, int seat, string phase, string reason, int frame)>();
            Action<ulong, uint, int, string, string, int> onDiagnostic = (seq, ordinal, seat, phase, reason, frame) =>
                diagnostics.Add((seq, ordinal, seat, phase, reason, frame));
            v3.PublicCallDiagnostic += onDiagnostic;
            var snapshots = new List<(string stage, Texture2D texture, int frame, long sampled)>();
            var capture = Application.isBatchMode ? null : Type.GetType("UnityEngine.ScreenCapture, UnityEngine.ScreenCaptureModule", true)!
                .GetMethod("CaptureScreenshotAsTexture", System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.Static, null, Type.EmptyTypes, null)!;
            Texture2D TakeFrame() => (Texture2D)capture!.Invoke(null, null)!;
            bool stopFrames = false, frameLimitExceeded = false;
            IEnumerator RecordFrames()
            {
                while (!stopFrames)
                {
                    yield return new WaitForEndOfFrame();
                    if (stopFrames) yield break;
                    if (publicFacts.Count == 0 && snapshots.Count >= 8)
                    {
                        UnityEngine.Object.Destroy(snapshots[0].texture);
                        snapshots.RemoveAt(0);
                    }
                    if (publicFacts.Count > 0 && snapshots.Count >= 180)
                    { frameLimitExceeded = true; yield break; }
                    snapshots.Add((publicFacts.Count == 0 ? "before" : "event", TakeFrame(), Time.frameCount,
                        (long)(Time.realtimeSinceStartupAsDouble * 1000.0)));
                }
            }
            Coroutine? frameRecorder = null;
            bool nextDiscard = false; ulong nextDiscardSeq = 0; uint nextDiscardOrdinal = 0;
            EventHandler<SessionViewState> onChanged = (_, state) =>
            {
                foreach (var ev in state.VisibleEventBatch.PlayableEvents)
                {
                    if (ev.Type == ProtocolEventType.TileDiscarded && ev.Seat == 2 && publicFacts.Count > 0 && ev.EventSeq > publicFacts[0].seq)
                    { nextDiscard = true; nextDiscardSeq = ev.EventSeq; nextDiscardOrdinal = ev.EventOrdinal; }
                    if (ev.Type == ProtocolEventType.ChiDeclared && ev.Seat == 2)
                    {
                        int count = Enumerable.Range(0, v3.ActiveMotionCount).Select(v3.GetActiveMotion)
                            .Count(p => p.Kind == V3MotionKind.Chi && p.EventSeq == ev.EventSeq && p.EventOrdinal == ev.EventOrdinal);
                        var graphic = (V3TableGraphic)typeof(V3TableView).GetField("_motionGraphic", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!.GetValue(v3)!;
                        var scheduler = (V3MotionScheduler)typeof(V3TableView).GetField("_motions", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!.GetValue(v3)!;
                        long started = scheduler.Tracks.FirstOrDefault(t => t.Plan.Kind == V3MotionKind.Chi && t.Plan.EventSeq == ev.EventSeq && t.Plan.EventOrdinal == ev.EventOrdinal)?.StartedMilliseconds ?? -1;
                        publicFacts.Add((ev.EventSeq, ev.EventOrdinal, ev.Seat, count, graphic.LastMotionTileCount, Time.frameCount, started));
                    }
                }
            };
            _coordinator!.Changed += onChanged;
            try
            {
                if (!Application.isBatchMode)
                {
                    frameRecorder = _presenter.StartCoroutine(RecordFrames());
                    yield return new WaitForEndOfFrame();
                }
                var before = _presenter.LatestView!;
                uint discard = ConfirmedInHandDiscardCandidate(before, 120);
                int slot = v3.CurrentState!.HandTileIds.IndexOf(discard);
                if (slot < 0 && v3.CurrentState.DrawnTileId == discard) slot = v3.CurrentState.Hand.Count;
                Assert.GreaterOrEqual(slot, 0);
                RaycastClick(v3.GetOwnSlotButton(slot)!.gameObject); yield return null;
                _receiptMark = _receipts.Count; RaycastClick(v3.GetOwnSlotButton(slot)!.gameObject);
                yield return WaitReceipt(CommandKind.SubmitAction, 15f);
                Assert.IsTrue(_waitOk, "The real discard click must produce a SubmitAction receipt; pending=" +
                    (_presenter.InteractionState.Pending != null) + ", decision=" + (_presenter.LatestView?.Own?.Decision != null) +
                    ", selection=" + _presenter.InteractionState.Selection.Kind + ", focused=" + Application.isFocused);
                Assert.AreEqual("APPLIED", _lastReceipt!.Status);
                float deadline = Time.realtimeSinceStartup + 45f;
                while (publicFacts.Count == 0 && Time.realtimeSinceStartup < deadline)
                {
                    var current = _presenter.LatestView;
                    if (_presenter.InteractionState.Pending == null && current?.Own?.Decision != null && current.Own.Decision.Candidates.Any(a => a.Action == PlayerActionKind.Pass))
                    {
                        string decisionId = current.Own.Decision.DecisionId;
                        yield return null;
                        if (_presenter.InteractionState.Pending != null || _presenter.LatestView?.Own?.Decision?.DecisionId != decisionId ||
                            !_presenter.LatestView.Own.Decision.Candidates.Any(a => a.Action == PlayerActionKind.Pass)) continue;
                        var pass = FindButton("PassButton");
                        if (pass.gameObject.activeInHierarchy && pass.interactable) RaycastClick(pass.gameObject);
                    }
                    yield return null;
                }
                Assert.AreEqual(1, publicFacts.Count, "A real accepted AI chi must reach the player event projection once.");
                var fact = publicFacts[0];
                TestContext.WriteLine($"public chi seat={fact.seat} seq={fact.seq} ordinal={fact.ordinal} meshFrame={fact.frame}");
                int screenSeat = PlayerTableV3Mapper.MapAbsoluteSeatToRelative(0, fact.seat);
                var waitStates = new List<string>();
                string lastWaitState = string.Empty;
                var waitScheduler = (V3MotionScheduler)typeof(V3TableView).GetField("_motions", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!.GetValue(v3)!;
                var waitQueue = (System.Collections.ICollection)typeof(V3TableView).GetField("_pendingPublicCalls", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!.GetValue(v3)!;
                var waitDraw = typeof(V3TableView).GetField("_publicDrawMotion", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!;
                var waitDora = typeof(V3TableView).GetField("_doraFlipEnd", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!;
                while (!diagnostics.Any(d => d.seq == fact.seq && d.ordinal == fact.ordinal && d.seat == screenSeat && d.phase == "completed") &&
                    Time.realtimeSinceStartup < deadline)
                {
                    string state = $"enabled={v3.isActiveAndEnabled},opening={v3.OpeningActive},queue={waitQueue.Count},draw={waitDraw.GetValue(v3) != null},dora={waitDora.GetValue(v3)},tracks=" +
                        string.Join(";", waitScheduler.Tracks.Select(t => $"{t.Plan.Kind}/{t.Plan.EventSeq}/{t.Plan.EventOrdinal}/{t.StartedMilliseconds}/{t.Plan.DurationMilliseconds}"));
                    if (state != lastWaitState) { waitStates.Add($"{Time.frameCount}:{Time.realtimeSinceStartupAsDouble:F3}:{state}"); lastWaitState = state; }
                    yield return null;
                }
                Assert.IsTrue(diagnostics.Any(d => d.seq == fact.seq && d.ordinal == fact.ordinal && d.seat == screenSeat && d.phase == "completed"),
                    "The accepted call must actually leave the queue and complete. Public diagnostics: " +
                    string.Join("|", diagnostics.Select(d => $"{d.seq}/{d.ordinal}/{d.seat}/{d.phase}/{d.reason}")) + " Wait states: " + string.Join("|", waitStates));
                if (!Application.isBatchMode) { yield return new WaitForEndOfFrame(); yield return new WaitForEndOfFrame(); stopFrames = true; }
                Assert.AreEqual(1, v3.CurrentState!.Public[screenSeat].Groups.Count);
                foreach (string phase in new[] { "planned", "started", "first-mesh", "completed" })
                    Assert.AreEqual(1, diagnostics.Count(d => d.seq == fact.seq && d.ordinal == fact.ordinal && d.seat == screenSeat && d.phase == phase),
                        "A confirmed public call must report one " + phase + " diagnostic.");
                Assert.IsFalse(diagnostics.Any(d => d.seq == fact.seq && d.ordinal == fact.ordinal && d.phase == "interrupted"));
                Assert.AreEqual(1, diagnostics.Count(d => d.seq == fact.seq && d.ordinal == fact.ordinal && d.seat == screenSeat && d.phase == "declaration-started"),
                    "The accepted call must start its declaration exactly once.");
                deadline = Time.realtimeSinceStartup + 15f;
                while (!nextDiscard && Time.realtimeSinceStartup < deadline) yield return null;
                Assert.IsTrue(nextDiscard, "The same AI must be able to make a later legal discard.");
                if (!Application.isBatchMode)
                {
                    Assert.IsFalse(frameLimitExceeded, "The bounded capture must not overflow.");
                    Assert.IsTrue(snapshots.Any(s => s.stage == "before" && s.frame < fact.frame));
                    int startedFrame = diagnostics.Single(d => d.seq == fact.seq && d.ordinal == fact.ordinal && d.phase == "started").frame;
                    int firstFrame = diagnostics.Single(d => d.seq == fact.seq && d.ordinal == fact.ordinal && d.phase == "first-mesh").frame;
                    int completedFrame = diagnostics.Single(d => d.seq == fact.seq && d.ordinal == fact.ordinal && d.phase == "completed").frame;
                    Assert.LessOrEqual(startedFrame, firstFrame); Assert.Less(firstFrame, completedFrame);
                    Assert.IsTrue(snapshots.Any(s => s.frame == firstFrame), "Capture the actual first rendered frame.");
                    Assert.IsTrue(snapshots.Any(s => s.frame > firstFrame && s.frame < completedFrame), "Capture an intermediate rendered frame.");
                    Assert.IsTrue(snapshots.Any(s => s.frame >= completedFrame), "Capture a landed frame.");
                    for (int i = 1; i < snapshots.Count; i++) Assert.AreEqual(snapshots[i - 1].frame + 1, snapshots[i].frame, "Screen frames must be consecutive.");
                    string directory = Path.Combine(CaptureOutputRoot(), "real-ai-opponent-chi-" + Guid.NewGuid().ToString("N"));
                    Directory.CreateDirectory(directory);
                    var rows = new List<string> { "stage,frame,monotonic_ms,event_seq,event_ordinal,seat,start_frame,first_mesh_frame,completed_frame,next_discard_seq,next_discard_ordinal" };
                    foreach (var shot in snapshots)
                    {
                        File.WriteAllBytes(Path.Combine(directory, shot.stage + "-" + shot.frame.ToString("D6") + ".png"), ImageConversion.EncodeToPNG(shot.texture));
                        rows.Add($"{shot.stage},{shot.frame},{shot.sampled},{fact.seq},{fact.ordinal},{fact.seat},{startedFrame},{firstFrame},{completedFrame},{nextDiscardSeq},{nextDiscardOrdinal}");
                        UnityEngine.Object.Destroy(shot.texture);
                    }
                    snapshots.Clear(); File.WriteAllLines(Path.Combine(directory, "frames.csv"), rows);
                }
            }
            finally
            {
                _coordinator!.Changed -= onChanged;
                v3.PublicCallDiagnostic -= onDiagnostic;
                stopFrames = true;
                if (frameRecorder != null && _presenter != null) _presenter.StopCoroutine(frameRecorder);
                if (snapshots.Count > 0)
                {
                    try
                    {
                        string failed = Path.Combine(CaptureOutputRoot(), "real-ai-opponent-chi-failed-" + Guid.NewGuid().ToString("N"));
                        Directory.CreateDirectory(failed);
                        var rows = new List<string> { "stage,frame,monotonic_ms" };
                        foreach (var shot in snapshots)
                        {
                            File.WriteAllBytes(Path.Combine(failed, shot.frame.ToString("D6") + ".png"), ImageConversion.EncodeToPNG(shot.texture));
                            rows.Add($"{shot.stage},{shot.frame},{shot.sampled}");
                        }
                        File.WriteAllLines(Path.Combine(failed, "frames.csv"), rows);
                    }
                    catch (Exception exception) { TestContext.WriteLine("Failure frame preservation: " + exception.GetType().Name); }
                }
                foreach (var shot in snapshots) UnityEngine.Object.Destroy(shot.texture);
                LocalLiteRunContext.ResetForTest();
                gameViewScope?.Dispose(); _captureGameViewScope = null;
            }
        }

        private static string CaptureOutputRoot() => Environment.GetEnvironmentVariable("V3_SCREENSHOT_DIR") ??
            Path.GetFullPath(Path.Combine(Application.dataPath, "..", "..", "..", "build", "v3-motion-6-3-1-20261220", "render-captures"));

        private static void RaycastClick(GameObject target)
        {
            UiInputLifecycle.Instance.OnResume(); UiInputLifecycle.Instance.OnFocusGained();
            Canvas.ForceUpdateCanvases();
            var canvas = target.GetComponentInParent<Canvas>();
            Assert.IsNotNull(canvas);
            var rect = (RectTransform)target.transform;
            var camera = canvas.renderMode == RenderMode.ScreenSpaceOverlay ? null : canvas.worldCamera;
            var pointer = new PointerEventData(EventSystem.current)
            {
                position = RectTransformUtility.WorldToScreenPoint(camera, rect.TransformPoint(rect.rect.center)),
                pointerId = -1, button = PointerEventData.InputButton.Left, eligibleForClick = true
            };
            var hits = new List<RaycastResult>(); EventSystem.current.RaycastAll(pointer, hits);
            // A control may be clipped by its parent or partly covered by another control;
            // locate an actual foremost point on the same control, never a different target.
            if (hits.Count == 0 || (hits[0].gameObject != target && !hits[0].gameObject.transform.IsChildOf(target.transform)))
            {
                bool found = false;
                for (int y = 1; y <= 5 && !found; y++) for (int x = 1; x <= 5 && !found; x++)
                {
                    Vector2 local = new Vector2(Mathf.Lerp(rect.rect.xMin, rect.rect.xMax, x / 6f), Mathf.Lerp(rect.rect.yMin, rect.rect.yMax, y / 6f));
                    pointer.position = RectTransformUtility.WorldToScreenPoint(camera, rect.TransformPoint(local));
                    hits.Clear(); EventSystem.current.RaycastAll(pointer, hits);
                    found = hits.Count > 0 && (hits[0].gameObject == target || hits[0].gameObject.transform.IsChildOf(target.transform));
                }
            }
            GameObject? top = hits.Count == 0 ? null : hits[0].gameObject;
            var sleeveDialog = GameObject.Find("SleeveBloomDialog");
            Assert.IsTrue(hits.Count > 0 && (hits[0].gameObject == target || hits[0].gameObject.transform.IsChildOf(target.transform)),
                "The real control must be the foremost raycast target; hits=" + hits.Count +
                " targetActive=" + target.activeInHierarchy + " topHasButton=" + (top != null && top.GetComponent<Button>() != null) +
                " topWithinSleeveDialog=" + (top != null && sleeveDialog != null && top.transform.IsChildOf(sleeveDialog.transform)) +
                " topIsOwnSlot=" + (top != null && top.name.StartsWith("V3OwnTileSlot_", StringComparison.Ordinal)) +
                " topSharesParent=" + (top != null && top.transform.parent == target.transform.parent) +
                " targetGraphicRaycast=" + (target.GetComponent<Graphic>()?.raycastTarget ?? false) +
                " topIsBackground=" + (top != null && top.name == "Background") +
                " targetRect=" + rect.rect + " screenPoint=" + pointer.position + " screen=" + Screen.width + "x" + Screen.height +
                " parentGroupsBlock=" + string.Join(",", target.GetComponentsInParent<CanvasGroup>(true).Select(g => g.blocksRaycasts ? "1" : "0")) +
                " graphicCulled=" + target.GetComponent<CanvasRenderer>().cull +
                " targetButtonInteractable=" + (target.GetComponent<Button>()?.interactable ?? false));
            ExecuteEvents.Execute(target, pointer, ExecuteEvents.pointerDownHandler);
            ExecuteEvents.Execute(target, pointer, ExecuteEvents.pointerUpHandler);
            ExecuteEvents.Execute(target, pointer, ExecuteEvents.pointerClickHandler);
        }

        [UnityTest]
        public IEnumerator BeamV3RealLocalHostUsesAuthorizedWallAndAppliedChoice()
        {
            yield return OpenAsync(C04PlayerCheatScenario.AuthorizedThreeCheats, true);
            yield return WaitView(v => v.Identity.IsPrivateAuthorized && v.Own?.Cheat != null && v.Own.Decision != null, 30f);
            Assert.IsTrue(_waitOk);
            _presenter!.ConfigureLocalLitePresentation(true);
            _presenter.SetUseV3Table(true);
            yield return null;
            var v3 = UnityEngine.Object.FindFirstObjectByType<V3TableView>();
            Assert.IsNotNull(v3);
            var initial = _presenter.LatestView!;
            uint discard = ConfirmedInHandDiscardCandidate(initial, initial.Own!.DrawnTileId ?? initial.Own.ClosedTiles[0]);
            int discardIndex = v3.CurrentState!.HandTileIds.IndexOf(discard);
            if (discardIndex < 0 && v3.CurrentState.DrawnTileId == discard) discardIndex = v3.CurrentState.Hand.Count;
            Assert.GreaterOrEqual(discardIndex, 0);
            var discardButton = v3.GetOwnSlotButton(discardIndex)!;
            _receiptMark = _receipts.Count;
            UiInputLifecycle.Instance.NotifySubmit(discardButton.gameObject); discardButton.onClick.Invoke();
            yield return null;
            Assert.IsTrue(FindButton("DiscardButton").interactable, "confirmed discard can be submitted");
            Click("DiscardButton");
            yield return WaitReceipt(CommandKind.SubmitAction, 15f);
            Assert.IsTrue(_waitOk, "initial discard receipt");
            Assert.AreEqual("APPLIED", _lastReceipt!.Status);
            yield return AdvanceToNextDealerTurn();
            Assert.IsTrue(_waitOk, "next dealer cheat window");
            Assert.IsTrue(FindButton("BeamSwapButton").interactable, "beam entry should be available at fixture start");
            _receiptMark = _receipts.Count;
            Click("BeamSwapButton");
            if (_presenter.LatestView!.Own!.Cheat!.LifecycleMode != PlayerCheatLifecycleMode.RuntimeArming)
            {
                yield return WaitReceipt(CommandKind.SubmitBeamSwap, 15f);
                Assert.IsTrue(_waitOk, "beam activation receipt");
                Assert.AreEqual("APPLIED", _lastReceipt!.Status, "beam activation status");
            }
            yield return WaitView(v => v.Own?.Cheat?.BeamSwap != null || v.Own?.Cheat?.ArmedCheatKind == PlayerArmedDrawCheatKind.BeamSwap, 15f);
            Assert.IsTrue(_waitOk, "beam offer or reservation");
            string acted = string.Empty;
            float deadline = Time.realtimeSinceStartup + 90f;
            while (Time.realtimeSinceStartup < deadline && _presenter.LatestView?.Own?.Cheat?.BeamSwap == null)
            {
                var view = _presenter.LatestView;
                var decision = view?.Own?.Decision;
                if (decision != null && _presenter.InteractionState.Pending == null && decision.DecisionId != acted)
                {
                    string? name = null;
                    foreach (var c in decision.Candidates)
                        if (c.Action == PlayerActionKind.DrawTile) { name = "DiscardButton"; break; }
                        else if (c.Action == PlayerActionKind.Pass) name = "PassButton";
                    if (name != null)
                    {
                        var button = FindButton(name);
                        if (button.gameObject.activeInHierarchy && button.interactable) { Click(name); acted = decision.DecisionId; }
                    }
                }
                yield return null;
            }
            var offer = _presenter.LatestView?.Own?.Cheat?.BeamSwap;
            Assert.IsNotNull(offer, "authorized offer");
            Assert.IsNotNull(_presenter.LatestView!.Own!.LocalWallPositions, "authorized wall positions");
            if (!v3.IsWallOpen) { Click("BeamSwapButton"); yield return null; }
            Assert.IsTrue(v3.IsWallOpen);
            int index = v3.CurrentState!.HandTileIds.FindIndex(id => offer!.SelectableHandTileIds.Contains(id));
            Assert.GreaterOrEqual(index, 0);
            var hand = v3.GetOwnSlotButton(index)!;
            UiInputLifecycle.Instance.NotifySubmit(hand.gameObject); hand.onClick.Invoke();
            yield return null;
            var target = v3.CurrentState!.WallSlots.FirstOrDefault(s => s.Selectable && offer!.Candidates.Any(c => c.CandidateId == s.CandidateId && c.TileId.HasValue));
            Assert.IsNotNull(target);
            string targetName = target!.Kind == 1 ? "WallCell_" + (target.Column * 4 + target.Row) : "WallSpecial_" + (target.Kind == 2 ? target.Index : 14 + target.Index);
            ClickV3Wall(v3.transform.Find("V3WallPanel/" + targetName)!.gameObject);
            yield return null;
            Assert.IsTrue(v3.CurrentState!.WallSlots.Any(s => s.CandidateId == target.CandidateId && s.Selected));
            _receiptMark = _receipts.Count;
            int starts = v3.MotionStartedCount;
            ClickV3Wall(v3.transform.Find("V3WallPanel/WallConfirm")!.gameObject);
            bool sawBeam = false;
            deadline = Time.realtimeSinceStartup + 15f;
            while (Time.realtimeSinceStartup < deadline && (_presenter.LatestView?.Own?.Cheat?.BeamSwap != null || !sawBeam))
            {
                for (int i = 0; i < v3.ActiveMotionCount; i++)
                    if (v3.GetActiveMotion(i).Kind == V3MotionKind.BeamIn)
                    {
                        sawBeam = true;
                    }
                yield return null;
            }
            yield return WaitReceipt(CommandKind.SubmitBeamSwapChoice, 15f);
            Assert.IsTrue(_waitOk);
            Assert.AreEqual("APPLIED", _lastReceipt!.Status);
            int stage = (int)typeof(TablePresenter).GetField("_beamMotionDiagnostic", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance)!.GetValue(_presenter);
            int viewStage = (int)typeof(V3TableView).GetField("_beamStartDiagnostic", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance)!.GetValue(v3);
            Assert.IsTrue(sawBeam && v3.MotionStartedCount > starts,
                "real authorized exchange must animate; sampled=" + sawBeam + " starts=" + (v3.MotionStartedCount - starts) + " stage=" + stage + " view=" + viewStage);
            Assert.IsNull(_presenter.LatestView!.Own!.Cheat!.BeamSwap);
        }

        private static void ClickV3Wall(GameObject target)
        {
            UiInputLifecycle.Instance.OnResume(); UiInputLifecycle.Instance.OnFocusGained();
            Canvas.ForceUpdateCanvases();
            var canvas = target.GetComponentInParent<Canvas>();
            var rt = (RectTransform)target.transform;
            var camera = canvas.renderMode == RenderMode.ScreenSpaceOverlay ? null : canvas.worldCamera;
            var pointer = new PointerEventData(EventSystem.current) { position = RectTransformUtility.WorldToScreenPoint(camera, rt.TransformPoint(rt.rect.center)), pointerId = -1, button = PointerEventData.InputButton.Left, eligibleForClick = true };
            var hits = new List<RaycastResult>(); EventSystem.current.RaycastAll(pointer, hits);
            Assert.IsTrue(hits.Count > 0 && (hits[0].gameObject == target || hits[0].gameObject.transform.IsChildOf(target.transform)), "wall target must receive the pointer");
            ExecuteEvents.Execute(target, pointer, ExecuteEvents.pointerDownHandler);
            ExecuteEvents.Execute(target, pointer, ExecuteEvents.pointerUpHandler);
            ExecuteEvents.Execute(target, pointer, ExecuteEvents.pointerClickHandler);
        }

        [UnityTest]
        public IEnumerator TileMarkReceiptStartsV3PulseOnRealLocalHost()
        {
            yield return OpenAsync(C04PlayerCheatScenario.AuthorizedThreeCheats);
            yield return WaitView(view => view.Identity.IsPrivateAuthorized && view.Own?.Cheat?.TileMark != null && view.Own.Decision != null, 30f);
            Assert.IsTrue(_waitOk);
            _presenter!.ConfigureLocalLitePresentation(true);
            _presenter.SetUseV3Table(true);
            yield return null;
            var v3 = UnityEngine.Object.FindFirstObjectByType<V3TableView>();
            Assert.IsNotNull(v3);
            var feeText = (TMPro.TextMeshProUGUI)typeof(TablePresenter).GetField("_cheatPointsText", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance)!.GetValue(_presenter);
            Color feeBase = feeText.color;
            long pointsBefore = _presenter.LatestView!.Own!.Cheat!.CheatPoints;
            int ledgerBefore = _presenter.LatestView.Own.Cheat.Ledger.Count;
            uint[] tiles = C04PlayerCheatChannelFactory.ProposedTileMarkTiles(C04PlayerCheatScenario.AuthorizedThreeCheats);
            Click("TileMarkButton");
            yield return null;
            foreach (uint tile in tiles)
            {
                int slot = v3.CurrentState!.HandTileIds.IndexOf(tile);
                if (slot < 0 && v3.CurrentState.DrawnTileId == tile) slot = v3.CurrentState.Hand.Count;
                Assert.GreaterOrEqual(slot, 0);
                Button button = v3.GetOwnSlotButton(slot)!;
                UiInputLifecycle.Instance.NotifySubmit(button.gameObject);
                button.onClick.Invoke();
                yield return null;
            }
            _receiptMark = _receipts.Count;
            TableReceiptResolvedEventArgs? feeReceipt = null;
            void CaptureReceipt(object? sender, TableReceiptResolvedEventArgs e)
            { if (e.Command.Kind == CommandKind.SubmitTileMark) feeReceipt = e; }
            _coordinator!.ReceiptResolved += CaptureReceipt;
            Click("ConfirmTileMarkButton");
            var idsField = typeof(V3TableView).GetField("_markPulseIds", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance)!;
            var feeField = typeof(TablePresenter).GetField("_cheatFeeFlashUntil", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance)!;
            bool sawPulse = false;
            bool sawFee = false;
            float deadline = Time.realtimeSinceStartup + 15f;
            while (Time.realtimeSinceStartup < deadline)
            {
                var ids = (HashSet<uint>)idsField.GetValue(v3);
                sawPulse |= ids.SetEquals(tiles);
                sawFee |= (float)feeField.GetValue(_presenter) > Time.realtimeSinceStartup;
                if (sawPulse && sawFee) break;
                yield return null;
            }
            Assert.IsTrue(sawPulse, "The applied receipt and authorized mark projection must start the V3 effect.");
            Assert.IsTrue(sawFee, "A matching applied debit and private ledger must pulse the owner's balance.");
            Assert.AreEqual(new Color(1f, .82f, .3f, 1f), feeText.color, "The actual balance HUD is visibly highlighted.");
            yield return WaitReceipt(CommandKind.SubmitTileMark, 15f);
            Assert.IsTrue(_waitOk);
            Assert.AreEqual("APPLIED", _lastReceipt!.Status);
            Assert.IsNotNull(feeReceipt);
            Assert.AreEqual(pointsBefore - 1, _presenter.LatestView!.Own!.Cheat!.CheatPoints);
            Assert.AreEqual(ledgerBefore + 1, _presenter.LatestView.Own.Cheat.Ledger.Count);
            yield return new WaitForSecondsRealtime(.2f);
            Assert.AreEqual(feeBase, feeText.color, "The real HUD pulse must end.");
            _presenter.OnSessionViewChanged(_coordinator, _coordinator.Current);
            _presenter.OnReceiptResolved(_coordinator, feeReceipt!);
            Assert.LessOrEqual((float)feeField.GetValue(_presenter), Time.realtimeSinceStartup, "Repeated view and receipt must not start a second pulse.");
            Assert.AreEqual(feeBase, feeText.color);
            Assert.AreEqual(ledgerBefore + 1, _presenter.LatestView!.Own!.Cheat!.Ledger.Count);
            _coordinator.ReceiptResolved -= CaptureReceipt;
        }

        [UnityTest]
        public IEnumerator AuthorizedThreeCheatsThroughPresenterWithExactPrivateLedger()
        {
            yield return OpenAsync(C04PlayerCheatScenario.AuthorizedThreeCheats);

            yield return WaitView(
                view => view.Identity.IsPrivateAuthorized &&
                        view.Own?.Cheat != null &&
                        view.Own.Decision != null,
                30f);
            Assert.IsTrue(_waitOk, "initial confirmed private cheat view");
            PlayerTableViewState initial = _presenter!.LatestView!;
            Assert.AreEqual(120, initial.Own!.Cheat!.CheatPoints);
            Assert.AreEqual(0, initial.Own.Cheat.Ledger.Count);
            yield return CaptureSnapshot();
            Assert.IsTrue(_waitOk, "initial authority snapshot");
            Assert.AreEqual(120, _snapshot!.balance);
            Assert.AreEqual(0, _snapshot.ledgerEntryCount);
            Assert136(_snapshot.audit);
            C04PhysicalSnapshot rawBefore = _snapshot;

            // G3-01 TileMark: 10 points, exactly one private ledger entry, 120 -> 110.
            uint[] markTiles = C04PlayerCheatChannelFactory
                .ProposedTileMarkTiles(C04PlayerCheatScenario.AuthorizedThreeCheats);
            _receiptMark = _receipts.Count;
            Click("TileMarkButton");
            yield return null;
            for (int i = 0; i < markTiles.Length; i++)
            {
                ClickHandEntity(markTiles[i]);
                yield return null;
            }

            Click("ConfirmTileMarkButton");
            yield return WaitReceipt(CommandKind.SubmitTileMark, 15f);
            Assert.IsTrue(_waitOk, "TileMark receipt");
            Assert.AreEqual("APPLIED", _lastReceipt!.Status, _lastReceipt.Reason);
            AssertRawAssociation("tile-mark", _lastReceipt, true);
            Assert.IsTrue(
                C04PlayerCheatProbe.TryAssociateRaw(
                    _capture!.SentFrom(0),
                    _capture.ReceivedFrom(0),
                    _lastReceipt.RequestId,
                    _lastReceipt.CommandVersion,
                    true,
                    out byte[]? rawCommand,
                    out byte[]? rawReceipt,
                    out byte[]? rawPublication),
                "B producer associates original command/receipt/publication");
            Assert.IsNotNull(rawCommand);
            Assert.IsNotNull(rawReceipt);
            Assert.IsNotNull(rawPublication);
            Assert.IsFalse(
                C04PlayerCheatProbe.TryAssociateRaw(
                    _capture.SentFrom(0),
                    _capture.ReceivedFrom(0),
                    "missing-request",
                    0,
                    true,
                    out _,
                    out _,
                    out _),
                "missing original request fails closed");
            Assert.IsFalse(
                C04PlayerCheatProbe.TryAssociateRaw(
                    Array.Empty<byte[]>(),
                    _capture.ReceivedFrom(0),
                    _lastReceipt.RequestId,
                    _lastReceipt.CommandVersion,
                    true,
                    out _,
                    out _,
                    out _),
                "missing command fails closed");
            Assert.IsFalse(
                C04PlayerCheatProbe.TryAssociateRaw(
                    _capture.SentFrom(0),
                    Array.Empty<byte[]>(),
                    _lastReceipt.RequestId,
                    _lastReceipt.CommandVersion,
                    true,
                    out _,
                    out _,
                    out _),
                "missing receipt fails closed");
            byte[][] withoutPublication = _capture.ReceivedFrom(0).Where(frame =>
            {
                Mahjong.Contracts.Wire.WireDecodeResult decoded =
                    Mahjong.Contracts.Wire.WireCodec.Decode(frame);
                return !(decoded.IsOk && decoded.Envelope != null &&
                         decoded.Envelope.MessageType == Mahjong.Contracts.Wire.MessageType.PlayerUpdate);
            }).ToArray();
            Assert.IsFalse(
                C04PlayerCheatProbe.TryAssociateRaw(
                    _capture.SentFrom(0),
                    withoutPublication,
                    _lastReceipt.RequestId,
                    _lastReceipt.CommandVersion,
                    true,
                    out _,
                    out _,
                    out _),
                "missing accepted publication fails closed");
            Assert.IsFalse(
                C04PlayerCheatProbe.TryAssociateRaw(
                    _capture.SentFrom(0),
                    _capture.ReceivedFrom(0),
                    _lastReceipt.RequestId,
                    _lastReceipt.CommandVersion + 9999UL,
                    true,
                    out _,
                    out _,
                    out _),
                "wrong command version fails closed");
            yield return WaitView(
                v => v.Own?.Cheat?.CheatPoints == 110 &&
                     v.Own.Cheat.Ledger.Count == 1 &&
                     v.Own.Cheat.TileMark != null,
                15f);
            Assert.IsTrue(_waitOk, "TileMark projection");
            Assert.AreEqual(-10, _presenter.LatestView!.Own!.Cheat!.Ledger[0].Amount);
            Assert.AreEqual(110, _presenter.LatestView.Own.Cheat.Ledger[0].BalanceAfter);
            yield return CaptureSnapshot();
            Assert.IsTrue(_waitOk, "TileMark authority snapshot");
            Assert.AreEqual(110, _snapshot!.balance);
            Assert.AreEqual(1, _snapshot.ledgerEntryCount);
            Assert136(_snapshot.audit);
            AddRawAction("tile-mark", _lastReceipt, rawBefore, _snapshot, true);
            rawBefore = _snapshot;

            // Discard and advance to the second dealer turn.
            yield return DiscardEntity(120u);
            Assert.IsTrue(_waitOk, "first discard");
            yield return AdvanceToNextDealerTurn();
            Assert.IsTrue(_waitOk, "second dealer turn");
            yield return CaptureSnapshot();
            Assert.IsTrue(_waitOk, "SleeveBloom command baseline snapshot");
            rawBefore = _snapshot!;

            // SleeveBloom activation (10) and a real SECOND swap.
            uint drawnBefore = _presenter.LatestView!.Own!.DrawnTileId!.Value;
            _receiptMark = _receipts.Count;
            Click("SleeveBloomButton");
            yield return WaitReceipt(CommandKind.SubmitSleeveBloom, 15f);
            Assert.IsTrue(_waitOk, "SleeveBloom receipt missing; window=" + _presenter.LatestView!.Own!.Cheat!.WindowId + " offer=" + (_presenter.LatestView.Own.Cheat.ImmediateSleeveBloom != null) + " pending=" + (_presenter.InteractionState.Pending?.Intent.Kind.ToString() ?? "null") + " points=" + _presenter.LatestView.Own.Cheat.CheatPoints);
            Assert.AreEqual("APPLIED", _lastReceipt!.Status, _lastReceipt.Reason);
            AssertRawAssociation("sleeve-bloom", _lastReceipt, true);
            yield return WaitView(
                v => v.Own?.Cheat?.CheatPoints == 100 &&
                     v.Own.Cheat.Ledger.Count == 2 &&
                     v.Own.Cheat.ImmediateSleeveBloom != null,
                15f);
            Assert.IsTrue(_waitOk, "SleeveBloom offer");
            PlayerSleeveBloomState offer = _presenter.LatestView!.Own!.Cheat.ImmediateSleeveBloom!;
            uint second = offer.SecondTileId!.Value;
            Assert.AreEqual(drawnBefore, offer.FirstTileId);
            Assert.AreNotEqual(drawnBefore, second);
            Assert.AreEqual(-10, _presenter.LatestView.Own.Cheat.Ledger[1].Amount);
            Assert.AreEqual(100, _presenter.LatestView.Own.Cheat.Ledger[1].BalanceAfter);
            yield return CaptureSnapshot();
            Assert.IsTrue(_waitOk, "SleeveBloom offer authority snapshot");
            Assert.AreEqual(100, _snapshot!.balance);
            Assert.AreEqual(2, _snapshot.ledgerEntryCount);
            Assert136(_snapshot.audit);
            AddRawAction("sleeve-bloom", _lastReceipt, rawBefore, _snapshot, true);
            rawBefore = _snapshot;
            Dictionary<uint, string> beforeSecond = ParsePositions(_snapshot.audit);
            StringAssert.StartsWith("HAND|0|", beforeSecond[drawnBefore]);
            StringAssert.StartsWith("WALL|", beforeSecond[second]);

            _receiptMark = _receipts.Count;
            Click("SleeveBloomButton");
            yield return null;
            _receiptMark = _receipts.Count;
            Click("SleeveSwapButton");
            yield return WaitReceipt(CommandKind.SubmitSleeveBloomChoice, 15f);
            Assert.IsTrue(_waitOk, "SleeveBloom choice receipt");
            Assert.AreEqual("APPLIED", _lastReceipt!.Status, _lastReceipt.Reason);
            AssertRawAssociation("sleeve-second", _lastReceipt, true);
            yield return WaitView(v => v.Own?.Cheat?.ImmediateSleeveBloom == null, 15f);
            Assert.IsTrue(_waitOk, "SleeveBloom resolved");
            PlayerTableViewState bloomed = _presenter.LatestView!;
            Assert.AreEqual(second, bloomed.Own!.DrawnTileId);
            Assert.AreEqual(100, bloomed.Own.Cheat!.CheatPoints);
            Assert.AreEqual(2, bloomed.Own.Cheat.Ledger.Count, "choice must not charge again");
            yield return CaptureSnapshot();
            Assert.IsTrue(_waitOk, "SECOND authority snapshot");
            Assert.AreEqual(100, _snapshot!.balance);
            Assert.AreEqual(2, _snapshot.ledgerEntryCount);
            Assert136(_snapshot.audit);
            AddRawAction("sleeve-second", _lastReceipt, rawBefore, _snapshot, true);
            rawBefore = _snapshot;
            Dictionary<uint, string> afterSecond = ParsePositions(_snapshot.audit);
            AssertOnlyExchange(beforeSecond, afterSecond, drawnBefore, second);
            StringAssert.StartsWith("WALL|", afterSecond[drawnBefore]);
            StringAssert.StartsWith("HAND|0|", afterSecond[second]);

            // The confirmed decision still carries the pre-swap candidate set. A real player
            // must discard one of those still-in-hand entities; the swapped-in drawn entity is
            // not a legal candidate for this decision.
            uint discardTile = ConfirmedInHandDiscardCandidate(bloomed, second);
            yield return DiscardEntity(discardTile);
            Assert.IsTrue(_waitOk, "second discard through a confirmed candidate");
            yield return AdvanceToNextDealerTurn();
            Assert.IsTrue(_waitOk, "third dealer turn");
            yield return CaptureSnapshot();
            Assert.IsTrue(_waitOk, "BeamSwap command baseline snapshot");
            rawBefore = _snapshot!;

            // BeamSwap activation (10) and a real SWAP.
            _receiptMark = _receipts.Count;
            Click("BeamSwapButton");
            yield return WaitReceipt(CommandKind.SubmitBeamSwap, 15f);
            Assert.IsTrue(_waitOk, "BeamSwap receipt");
            Assert.AreEqual("APPLIED", _lastReceipt!.Status, _lastReceipt.Reason);
            AssertRawAssociation("beam-swap", _lastReceipt, true);
            yield return WaitView(
                v => v.Own?.Cheat?.CheatPoints == 90 &&
                     v.Own.Cheat.Ledger.Count == 3 &&
                     v.Own.Cheat.BeamSwap != null,
                15f);
            Assert.IsTrue(_waitOk, "BeamSwap offer");
            PlayerBeamSwapState beam = _presenter.LatestView!.Own!.Cheat.BeamSwap!;
            Assert.Greater(beam.Candidates.Count, 0);
            Assert.Greater(beam.SelectableHandTileIds.Count, 0);
            Assert.AreEqual(-10, _presenter.LatestView.Own.Cheat.Ledger[2].Amount);
            Assert.AreEqual(90, _presenter.LatestView.Own.Cheat.Ledger[2].BalanceAfter);

            PlayerBeamSwapCandidateState targetCandidate = beam.Candidates.First(c => c.TileId.HasValue);
            uint targetIndex = 0;
            for (int i = 0; i < beam.Candidates.Count; i++)
            {
                if (ReferenceEquals(beam.Candidates[i], targetCandidate))
                {
                    targetIndex = (uint)i;
                    break;
                }
            }

            uint targetTile = targetCandidate.TileId!.Value;
            uint handTile = beam.SelectableHandTileIds[0];
            Assert.AreNotEqual(handTile, targetTile);
            yield return CaptureSnapshot();
            Assert.IsTrue(_waitOk, "BeamSwap offer authority snapshot");
            Assert.AreEqual(90, _snapshot!.balance);
            Assert.AreEqual(3, _snapshot.ledgerEntryCount);
            Assert136(_snapshot.audit);
            AddRawAction("beam-swap", _lastReceipt, rawBefore, _snapshot, true);
            rawBefore = _snapshot;
            Dictionary<uint, string> beforeSwap = ParsePositions(_snapshot.audit);
            StringAssert.StartsWith("HAND|0|", beforeSwap[handTile]);
            string targetBefore = beforeSwap[targetTile];

            _receiptMark = _receipts.Count;
            Click("BeamSwapButton");
            yield return null;
            Click("BeamSlot_" + targetIndex.ToString(System.Globalization.CultureInfo.InvariantCulture));
            yield return null;
            ClickHandEntity(handTile);
            yield return null;
            _receiptMark = _receipts.Count;
            Click("ConfirmBeamSwapButton");
            yield return WaitReceipt(CommandKind.SubmitBeamSwapChoice, 15f);
            Assert.IsTrue(_waitOk, "BeamSwap choice receipt");
            Assert.AreEqual("APPLIED", _lastReceipt!.Status, _lastReceipt.Reason);
            AssertRawAssociation("beam-swap-choice", _lastReceipt, true);
            yield return WaitView(v => v.Own?.Cheat?.BeamSwap == null, 15f);
            Assert.IsTrue(_waitOk, "BeamSwap resolved");
            PlayerTableViewState final = _presenter.LatestView!;
            Assert.AreEqual(90, final.Own!.Cheat!.CheatPoints);
            Assert.AreEqual(3, final.Own.Cheat.Ledger.Count);
            Assert.AreEqual(90, final.Own.Cheat.Ledger[2].BalanceAfter);

            yield return CaptureSnapshot();
            Assert.IsTrue(_waitOk, "SWAP final authority snapshot");
            Assert.AreEqual(90, _snapshot!.balance);
            Assert.AreEqual(3, _snapshot.ledgerEntryCount);
            Assert136(_snapshot.audit);
            AddRawAction("beam-swap-choice", _lastReceipt, rawBefore, _snapshot, true);
            AssertAssociationRejections();
            ExportProducerSmoke(true);
            Dictionary<uint, string> afterSwap = ParsePositions(_snapshot.audit);
            AssertOnlyExchange(beforeSwap, afterSwap, handTile, targetTile);
            StringAssert.StartsWith("HAND|0|", afterSwap[targetTile]);
            Assert.AreEqual(targetBefore, afterSwap[handTile], "hand entity moves to exact target slot");
        }

        private static uint ConfirmedInHandDiscardCandidate(PlayerTableViewState view, uint preferred)
        {
            PlayerDecisionState decision = view.Own!.Decision!;
            uint fallback = uint.MaxValue;
            bool foundFallback = false;
            for (int i = 0; i < decision.Candidates.Count; i++)
            {
                PlayerLegalActionState candidate = decision.Candidates[i];
                if (candidate.Action != PlayerActionKind.DiscardTile)
                {
                    continue;
                }

                for (int t = 0; t < candidate.TileIds.Count; t++)
                {
                    uint tile = candidate.TileIds[t];
                    bool inHand = view.Own.DrawnTileId == tile || view.Own.ClosedTiles.Contains(tile);
                    if (!inHand)
                    {
                        continue;
                    }

                    if (tile == preferred)
                    {
                        return tile;
                    }

                    if (!foundFallback)
                    {
                        fallback = tile;
                        foundFallback = true;
                    }
                }
            }

            Assert.IsTrue(foundFallback, "confirmed decision exposes an in-hand discard candidate");
            return fallback;
        }

        [UnityTest]
        public IEnumerator UnauthorizedDecisionReceiptIsRejectedWithoutVisibleDelta()
        {
            yield return OpenAsync(C04PlayerCheatScenario.AuthorizedThreeCheats);
            yield return WaitView(
                view => view.Identity.IsPrivateAuthorized &&
                        view.Own?.Cheat != null &&
                        view.Own.Decision != null,
                30f);
            Assert.IsTrue(_waitOk, "initial confirmed private cheat view");
            PlayerTableViewState before = _presenter!.LatestView!;
            ulong version = before.Identity.StateVersion;
            long points = before.Own!.Cheat!.CheatPoints;
            int entries = before.Own.Cheat.Ledger.Count;

            string requestId = "c04-playmode-unauthorized-" + Guid.NewGuid().ToString("N");
            BusinessPayload payload = CommandPayloadFactory.SubmitTileMark(
                before.Identity.RoundId,
                "c04-no-such-decision",
                before.Own.Decision!.ControlEpoch,
                C04PlayerCheatChannelFactory
                    .ProposedTileMarkTiles(C04PlayerCheatScenario.AuthorizedThreeCheats));
            var command = new ProtocolCommand(
                CommandKind.SubmitTileMark,
                payload,
                new RequestId(requestId),
                new RequestScopeId(before.Identity.ScopeId),
                new StateVersion(before.Identity.StateVersion),
                new RoundId(before.Identity.RoundId),
                decisionId: new DecisionId("c04-no-such-decision"),
                controlEpoch: new ControlEpoch(before.Own.Decision.ControlEpoch));

            yield return CaptureSnapshot();
            Assert.IsTrue(_waitOk, "authority snapshot before unauthorized attempt");
            C04PhysicalSnapshot beforeAuthority = _snapshot!;
            Assert136(beforeAuthority.audit);

            var submission = new TaskCompletionSource<CommandSubmission>(
                TaskCreationOptions.RunContinuationsAsynchronously);
            _ = SubmitAsync(command, submission);
            yield return WaitTask(submission.Task, 15f);
            Assert.IsTrue(_waitOk, "unauthorized submission reached the sink");
            yield return WaitReceiptById(requestId, 15f);
            Assert.IsTrue(_waitOk, "unauthorized receipt");
            Assert.AreEqual("REJECTED", _lastReceipt!.Status, _lastReceipt.Reason);
            Assert.AreEqual("DECISION_MISMATCH", _lastReceipt.Reason);
            Assert.AreEqual(requestId, _lastReceipt.RequestId);
            AssertRawAssociation("unauthorized", _lastReceipt, false);
            Assert.IsFalse(string.IsNullOrEmpty(_lastReceipt.PayloadSha256), "unauthorized original payload digest");

            yield return new WaitForSecondsRealtime(0.25f);
            PlayerTableViewState after = _presenter.LatestView!;
            Assert.AreEqual(version, after.Identity.StateVersion);
            Assert.AreEqual(points, after.Own!.Cheat!.CheatPoints);
            Assert.AreEqual(entries, after.Own.Cheat.Ledger.Count);

            yield return CaptureSnapshot();
            Assert.IsTrue(_waitOk, "authority snapshot after unauthorized rejection");
            C04PhysicalSnapshot afterAuthority = _snapshot!;
            Assert.AreEqual(beforeAuthority.stateVersion, afterAuthority.stateVersion);
            Assert.AreEqual(beforeAuthority.eventSeq, afterAuthority.eventSeq);
            Assert.AreEqual(beforeAuthority.cheatFingerprint, afterAuthority.cheatFingerprint);
            Assert.AreEqual(beforeAuthority.tilesSha256, afterAuthority.tilesSha256);
            Assert.AreEqual(beforeAuthority.audit, afterAuthority.audit);
            Assert.AreEqual(beforeAuthority.ledgerEntryCount, afterAuthority.ledgerEntryCount);
            Assert.AreEqual(beforeAuthority.balance, afterAuthority.balance);
            Assert136(afterAuthority.audit);
        }

        [UnityTest]
        public IEnumerator InsufficientFundsIsRejectedByRealPresenterWithZeroAuthorityDelta()
        {
            yield return OpenAsync(C04PlayerCheatScenario.InsufficientBalance);
            yield return WaitView(
                view => view.Identity.IsPrivateAuthorized &&
                        view.Own?.Cheat != null &&
                        view.Own.Decision != null,
                30f);
            Assert.IsTrue(_waitOk, "initial insufficient-funds scene view");
            Assert.AreEqual(120, _presenter!.LatestView!.Own!.Cheat!.CheatPoints);

            PlayerTableViewState negativeInitial = _presenter.LatestView!;
            yield return CaptureSnapshot();
            Assert.IsTrue(_waitOk, "negative initial authority snapshot");
            C04PhysicalSnapshot negativeBefore = _snapshot!;
            string unauthorizedId = "c04-playmode-negative-unauthorized-" + Guid.NewGuid().ToString("N");
            BusinessPayload unauthorizedPayload = CommandPayloadFactory.SubmitTileMark(
                negativeInitial.Identity.RoundId,
                "c04-no-such-decision",
                negativeInitial.Own!.Decision!.ControlEpoch,
                C04PlayerCheatChannelFactory.ProposedTileMarkTiles(
                    C04PlayerCheatScenario.InsufficientBalance));
            var unauthorizedCommand = new ProtocolCommand(
                CommandKind.SubmitTileMark,
                unauthorizedPayload,
                new RequestId(unauthorizedId),
                new RequestScopeId(negativeInitial.Identity.ScopeId),
                new StateVersion(negativeInitial.Identity.StateVersion),
                new RoundId(negativeInitial.Identity.RoundId),
                decisionId: new DecisionId("c04-no-such-decision"),
                controlEpoch: new ControlEpoch(negativeInitial.Own.Decision.ControlEpoch));
            var unauthorizedSubmission = new TaskCompletionSource<CommandSubmission>(
                TaskCreationOptions.RunContinuationsAsynchronously);
            _ = SubmitAsync(unauthorizedCommand, unauthorizedSubmission);
            yield return WaitTask(unauthorizedSubmission.Task, 15f);
            Assert.IsTrue(_waitOk, "negative unauthorized submission");
            yield return WaitReceiptById(unauthorizedId, 15f);
            Assert.IsTrue(_waitOk, "negative unauthorized receipt");
            Assert.AreEqual("REJECTED", _lastReceipt!.Status, _lastReceipt.Reason);
            Assert.AreEqual("DECISION_MISMATCH", _lastReceipt.Reason);
            yield return new WaitForSecondsRealtime(0.25f);
            yield return CaptureSnapshot();
            Assert.IsTrue(_waitOk, "negative unauthorized authority snapshot");
            C04PhysicalSnapshot negativeAfter = _snapshot!;
            Assert.AreEqual(negativeBefore.stateVersion, negativeAfter.stateVersion);
            Assert.AreEqual(negativeBefore.eventSeq, negativeAfter.eventSeq);
            Assert.AreEqual(negativeBefore.cheatFingerprint, negativeAfter.cheatFingerprint);
            Assert.AreEqual(negativeBefore.tilesSha256, negativeAfter.tilesSha256);
            Assert.AreEqual(negativeBefore.audit, negativeAfter.audit);
            Assert.AreEqual(negativeBefore.ledgerEntryCount, negativeAfter.ledgerEntryCount);
            Assert.AreEqual(negativeBefore.balance, negativeAfter.balance);
            AddRawAction("unauthorized", _lastReceipt, negativeBefore, negativeAfter, false);

            yield return DiscardEntity(120u);
            Assert.IsTrue(_waitOk, "initial discard");
            yield return AdvanceToNextDealerTurn();
            Assert.IsTrue(_waitOk, "second dealer turn");

            for (int turn = 0; turn < 12; turn++)
            {
                _receiptMark = _receipts.Count;
                Click("SleeveBloomButton");
                yield return WaitReceipt(CommandKind.SubmitSleeveBloom, 15f);
                Assert.IsTrue(_waitOk, "SleeveBloom activation #" + turn);
                Assert.AreEqual("APPLIED", _lastReceipt!.Status, _lastReceipt.Reason);
                long expected = 120 - (10 * (turn + 1));
                yield return WaitView(
                    v => v.Own?.Cheat?.CheatPoints == expected &&
                         v.Own.Cheat.ImmediateSleeveBloom != null,
                    15f);
                Assert.IsTrue(_waitOk, "SleeveBloom offer #" + turn);

                _receiptMark = _receipts.Count;
                Click("SleeveBloomButton");
                yield return null;
                _receiptMark = _receipts.Count;
                Click("SleeveStoreButton");
                yield return WaitReceipt(CommandKind.SubmitSleeveBloomChoice, 15f);
                Assert.IsTrue(_waitOk, "SleeveBloom choice #" + turn);
                Assert.AreEqual("APPLIED", _lastReceipt!.Status, _lastReceipt.Reason);
                yield return WaitView(v => v.Own?.Cheat?.ImmediateSleeveBloom == null, 15f);
                Assert.IsTrue(_waitOk, "SleeveBloom resolved #" + turn);

                uint tile = _presenter.LatestView!.Own!.DrawnTileId ??
                            _presenter.LatestView.Own.ClosedTiles[0];
                yield return DiscardEntity(tile);
                Assert.IsTrue(_waitOk, "discard #" + turn);
                if (turn + 1 < 12)
                {
                    yield return AdvanceToNextDealerTurn();
                    Assert.IsTrue(_waitOk, "next dealer turn #" + turn + " " + _advanceDiagnostic);
                }
            }

            yield return WaitView(v => v.Own?.Cheat?.CheatPoints == 0, 15f);
            Assert.IsTrue(_waitOk, "balance 0 after twelve legal activations");
            yield return AdvanceToNextDealerTurn();
            Assert.IsTrue(_waitOk, "underfunded dealer turn");

            yield return CaptureSnapshot();
            Assert.IsTrue(_waitOk, "authority snapshot before underfunded attempt");
            C04PhysicalSnapshot before = _snapshot!;
            Assert.AreEqual(0, before.balance);
            Assert.AreEqual(12, before.ledgerEntryCount);
            Assert136(before.audit);

            _receiptMark = _receipts.Count;
            Click("SleeveBloomButton");
            yield return WaitReceipt(CommandKind.SubmitSleeveBloom, 15f);
            Assert.IsTrue(_waitOk, "underfunded receipt");
            Assert.AreEqual("REJECTED", _lastReceipt!.Status, _lastReceipt.Reason);
            Assert.AreEqual("CHEAT_INSUFFICIENT_FUNDS", _lastReceipt.Reason);
            AssertRawAssociation("insufficient-funds", _lastReceipt, false);

            yield return new WaitForSecondsRealtime(0.25f);
            yield return CaptureSnapshot();
            Assert.IsTrue(_waitOk, "authority snapshot after underfunded rejection");
            C04PhysicalSnapshot after = _snapshot!;
            Assert.AreEqual(before.stateVersion, after.stateVersion);
            Assert.AreEqual(before.eventSeq, after.eventSeq);
            Assert.AreEqual(before.cheatFingerprint, after.cheatFingerprint);
            Assert.AreEqual(before.tilesSha256, after.tilesSha256);
            Assert.AreEqual(before.audit, after.audit);
            Assert.AreEqual(before.ledgerEntryCount, after.ledgerEntryCount);
            Assert.AreEqual(before.balance, after.balance);
            Assert136(after.audit);
            AddRawAction("insufficient-funds", _lastReceipt, before, after, false);
            ExportProducerSmoke(false);
        }

        // -------------------------------------------------------------- composition

        private IEnumerator OpenAsync(C04PlayerCheatScenario kind, bool revealLocalWallPositions = false, ILocalOrdinaryPolicy? policy = null,
            Func<UnityAppPaths, ITableChannelFactory>? controlledFactory = null, bool preloadTable = false)
        {
            _rawActions.Clear();
            _producerSmokeRoot = Path.GetFullPath(Path.Combine(
                Application.dataPath,
                "..",
                "build",
                "c04-b-producer-smoke",
                Guid.NewGuid().ToString("N")));
            Directory.CreateDirectory(_producerSmokeRoot);
            _root = Path.GetFullPath(Path.Combine(
                Application.dataPath,
                "..",
                "build",
                "c04-playmode",
                Guid.NewGuid().ToString("N")));
            Directory.CreateDirectory(_root);
            var paths = new UnityAppPaths(_root);
            _capture = new C04RawFrameCapture();
            _factory = new C04PlayerCheatChannelFactory(
                paths,
                kind,
                "c04-playmode",
                capture: _capture,
                revealLocalWallPositions: revealLocalWallPositions,
                ordinaryPolicyForTest: policy);
            _dispatcher = new MainThreadDispatcher(512);
            var pumpGo = new GameObject("C04PlayerCheatDispatcherPump");
            UnityEngine.Object.DontDestroyOnLoad(pumpGo);
            _pump = pumpGo.AddComponent<DispatcherPump>();
            _pump.Dispatcher = _dispatcher;
            _composition = new AppComposition(
                new AppConfig { localLiteMode = revealLocalWallPositions },
                _dispatcher,
                themeProvider: null,
                channelFactory: controlledFactory != null ? controlledFactory(paths) : _factory,
                persistentDataPath: _root);

            if (preloadTable)
            {
                AsyncOperation preload = SceneManager.LoadSceneAsync("Table", LoadSceneMode.Single);
                while (preload != null && !preload.isDone) yield return null;
                yield return null;
            }

            var open = new TaskCompletionSource<SessionCoordinator>(
                TaskCreationOptions.RunContinuationsAsynchronously);
            _ = OpenSessionAsync(open);
            yield return WaitTask(open.Task, 30f);
            Assert.IsTrue(_waitOk, "real local session opened");
            _coordinator = open.Task.Result;
            _coordinator.ReceiptResolved += OnReceiptResolved;

            if (!preloadTable)
            {
                AsyncOperation load = SceneManager.LoadSceneAsync("Table", LoadSceneMode.Single);
                while (load != null && !load.isDone) yield return null;
            }

            yield return null;
            yield return null;
            yield return null;
            _presenter = UnityEngine.Object.FindFirstObjectByType<TablePresenter>();
            Assert.IsNotNull(_presenter, "TablePresenter in Table scene");
            _presenter!.Initialize(null, _coordinator, _coordinator);
            yield return null;
            yield return null;
        }

        private async Task OpenSessionAsync(TaskCompletionSource<SessionCoordinator> completion)
        {
            try
            {
                SessionCoordinator coordinator = await _composition!.OpenLocalSessionAsync(CancellationToken.None);
                completion.TrySetResult(coordinator);
            }
            catch (Exception exception)
            {
                completion.TrySetException(exception);
            }
        }

        private async Task SubmitAsync(
            ProtocolCommand command,
            TaskCompletionSource<CommandSubmission> completion)
        {
            try
            {
                CommandSubmission submission = await _coordinator!.SubmitAsync(command, CancellationToken.None);
                completion.TrySetResult(submission);
            }
            catch (Exception exception)
            {
                completion.TrySetException(exception);
            }
        }

        private void OnReceiptResolved(object? sender, TableReceiptResolvedEventArgs args)
        {
            _receipts.Add(new Receipt
            {
                RequestId = args.Command.RequestId,
                Kind = args.Command.Kind,
                Status = args.Resolution.ReceiptStatus.ToString().ToUpperInvariant(),
                Reason = args.Resolution.ReasonCode ?? string.Empty,
                PayloadSha256 = args.Command.DigestSha256,
                CommandVersion = args.Resolution.CommandVersion?.Value ?? 0
            });
        }

        // -------------------------------------------------------------- UI driving

        private Button FindButton(string name)
        {
            Button[] buttons = _presenter!.GetComponentsInChildren<Button>(true);
            for (int i = 0; i < buttons.Length; i++)
            {
                if (string.Equals(buttons[i].name, name, StringComparison.Ordinal))
                {
                    return buttons[i];
                }
            }

            throw new InvalidOperationException("Table button not found: " + name);
        }

        private void Click(string name)
        {
            Button button = FindButton(name);
            UiInputLifecycle.Instance.NotifySubmit(button.gameObject);
            button.onClick.Invoke();
        }

        private void ClickHandEntity(uint tileId)
        {
            if (_presenter?.LatestView?.Own == null)
            {
                return;
            }

            IReadOnlyList<uint> closed = _presenter.LatestView.Own.ClosedTiles;
            for (int i = 0; i < closed.Count; i++)
            {
                if (closed[i] == tileId)
                {
                    Click("HandTile_" + i.ToString(System.Globalization.CultureInfo.InvariantCulture));
                    return;
                }
            }

            if (_presenter.LatestView.Own.DrawnTileId == tileId)
            {
                Click("DrawnTile");
            }
        }

        private IEnumerator DiscardEntity(uint tileId)
        {
            _waitOk = false;
            PlayerTableViewState? before = _presenter?.LatestView;
            if (before?.Own?.Decision == null)
            {
                yield break;
            }

            uint selected = ConfirmedInHandDiscardCandidate(before, tileId);
            ClickHandEntity(selected);
            yield return null;
            Button discard = FindButton("DiscardButton");
            AssertSelectedDiscardHighlight(selected, before);
            if (!discard.gameObject.activeSelf || !discard.interactable)
            {
                yield break;
            }

            _receiptMark = _receipts.Count;
            Click("DiscardButton");
            ulong version = before.Identity.StateVersion;
            yield return WaitReceipt(CommandKind.SubmitAction, 15f);
            if (!_waitOk || _lastReceipt == null ||
                !string.Equals(_lastReceipt.Status, "APPLIED", StringComparison.Ordinal))
            {
                yield break;
            }

            yield return WaitView(v => v.Identity.StateVersion > version, 15f);
        }

        private IEnumerator AdvanceToNextDealerTurn()
        {
            _waitOk = false;
            _advanceDiagnostic = "no view";
            ulong version = _presenter?.LatestView?.Identity.StateVersion ?? 0;
            float deadline = Time.realtimeSinceStartup + 90f;
            while (Time.realtimeSinceStartup < deadline)
            {
                PlayerTableViewState? view = _presenter?.LatestView;
                if (view != null)
                    _advanceDiagnostic = "phase=" + view.Board.Phase + " current=" + view.Board.CurrentSeat +
                        " decision=" + (view.Own?.Decision != null) + " pending=" + (_presenter?.InteractionState.Pending != null);
                if (view != null && view.Identity.StateVersion > version)
                {
                    if (view.Board.Phase == PlayerGamePhase.CheatWindow &&
                        view.Board.CurrentSeat == 0 &&
                        view.Own?.Decision != null)
                    {
                        _waitOk = true;
                        yield break;
                    }

                    if (view.Own?.Decision != null)
                    {
                        if (view.Board.CurrentSeat == 0 &&
                            (view.Board.Phase == PlayerGamePhase.CheatWindow ||
                             view.Board.Phase == PlayerGamePhase.Discard))
                        {
                            uint requested = view.Own.DrawnTileId ?? view.Own.ClosedTiles[0];
                            uint tile = ConfirmedInHandDiscardCandidate(view, requested);
                            ClickHandEntity(tile);
                            yield return null;
                            Button discard = FindButton("DiscardButton");
                            if (!discard.gameObject.activeSelf || !discard.interactable)
                            {
                                _waitOk = false;
                                yield break;
                            }

                            Click("DiscardButton");
                            version = view.Identity.StateVersion;
                            yield return null;
                            continue;
                        }

                        if ((view.Board.Phase == PlayerGamePhase.ResponseWindow ||
                             view.Board.Phase == PlayerGamePhase.ChankanWindow) &&
                            view.Own.Decision.Candidates.Any(a => a.Action == PlayerActionKind.Pass))
                        {
                            Click("PassButton");
                            version = view.Identity.StateVersion;
                            yield return null;
                            continue;
                        }
                    }
                }

                yield return null;
            }
        }

        // -------------------------------------------------------------- waits

        private IEnumerator WaitView(Func<PlayerTableViewState, bool> predicate, float timeoutSeconds)
        {
            _waitOk = false;
            float deadline = Time.realtimeSinceStartup + timeoutSeconds;
            while (Time.realtimeSinceStartup < deadline)
            {
                PlayerTableViewState? view = _presenter?.LatestView;
                if (view != null && predicate(view))
                {
                    _waitOk = true;
                    yield break;
                }

                yield return null;
            }
        }

        private IEnumerator WaitReceipt(CommandKind kind, float timeoutSeconds)
        {
            _waitOk = false;
            _lastReceipt = null;
            int start = _receiptMark;
            float deadline = Time.realtimeSinceStartup + timeoutSeconds;
            while (Time.realtimeSinceStartup < deadline)
            {
                for (int i = start; i < _receipts.Count; i++)
                {
                    if (_receipts[i].Kind == kind)
                    {
                        _lastReceipt = _receipts[i];
                        _waitOk = true;
                        yield break;
                    }
                }

                yield return null;
            }
        }

        private IEnumerator WaitReceiptById(string requestId, float timeoutSeconds)
        {
            _waitOk = false;
            _lastReceipt = null;
            float deadline = Time.realtimeSinceStartup + timeoutSeconds;
            while (Time.realtimeSinceStartup < deadline)
            {
                for (int i = _receipts.Count - 1; i >= 0; i--)
                {
                    if (string.Equals(_receipts[i].RequestId, requestId, StringComparison.Ordinal))
                    {
                        _lastReceipt = _receipts[i];
                        _waitOk = true;
                        yield break;
                    }
                }

                yield return null;
            }
        }

        private IEnumerator WaitTask(Task task, float timeoutSeconds)
        {
            _waitOk = false;
            float deadline = Time.realtimeSinceStartup + timeoutSeconds;
            while (!task.IsCompleted && Time.realtimeSinceStartup < deadline)
            {
                yield return null;
            }

            _waitOk = task.IsCompleted && !task.IsFaulted && !task.IsCanceled;
            if (!_waitOk)
            {
                Debug.LogWarning("C04_PLAYMODE_TASK_FAILED: " + (task.Exception?.ToString() ?? "timeout"));
            }
        }

        private void AssertAssociationRejections()
        {
            Receipt mark = _receipts.First(r => r.Kind == CommandKind.SubmitTileMark);
            Receipt sleeve = _receipts.First(r => r.Kind == CommandKind.SubmitSleeveBloom);
            byte[][] sent = _capture!.SentFrom(0);
            byte[][] received = _capture.ReceivedFrom(0);

            Assert.IsFalse(
                C04PlayerCheatProbe.TryAssociateRaw(
                    sent, received, mark.RequestId, sleeve.CommandVersion, true, out _, out _, out _),
                "another existing accepted version must not bind the mark request");

            byte[][] rejectedReceipt = CloneFrames(received);
            bool mutatedReceipt = false;
            for (int i = 0; i < rejectedReceipt.Length; i++)
            {
                Mahjong.Contracts.Wire.WireDecodeResult decoded =
                    Mahjong.Contracts.Wire.WireCodec.Decode(rejectedReceipt[i]);
                if (decoded.IsOk && decoded.Envelope != null &&
                    decoded.Envelope.MessageType == Mahjong.Contracts.Wire.MessageType.Receipt &&
                    string.Equals(decoded.Envelope.RequestId, mark.RequestId, StringComparison.Ordinal))
                {
                    Mahjong.Contracts.Wire.Envelope envelope =
                        Mahjong.Contracts.Wire.Envelope.Parser.ParseFrom(rejectedReceipt[i]);
                    envelope.Receipt.Status = Mahjong.Contracts.Wire.ReceiptStatus.Rejected;
                    rejectedReceipt[i] = envelope.ToByteArray();
                    mutatedReceipt = true;
                    break;
                }
            }

            Assert.IsTrue(mutatedReceipt, "mark receipt mutated for negative control");
            Assert.IsFalse(
                C04PlayerCheatProbe.TryAssociateRaw(
                    sent, rejectedReceipt, mark.RequestId, mark.CommandVersion, true, out _, out _, out _),
                "positive association must reject a typed REJECTED receipt");

            AssertForeignPublication(sent, received, mark, "session");
            AssertForeignPublication(sent, received, mark, "room");
        }

        private void AssertForeignPublication(byte[][] sent, byte[][] received, Receipt mark, string field)
        {
            byte[][] mutated = CloneFrames(received);
            bool changed = false;
            for (int i = 0; i < mutated.Length; i++)
            {
                Mahjong.Contracts.Wire.WireDecodeResult decoded =
                    Mahjong.Contracts.Wire.WireCodec.Decode(mutated[i]);
                if (!decoded.IsOk || decoded.Envelope == null ||
                    decoded.Envelope.MessageType != Mahjong.Contracts.Wire.MessageType.PlayerUpdate ||
                    decoded.Envelope.PlayerUpdate == null ||
                    !decoded.Envelope.PlayerUpdate.VisibleEvents.Any(
                        ev => ev.CommandVersion == mark.CommandVersion))
                {
                    continue;
                }

                Mahjong.Contracts.Wire.Envelope envelope =
                    Mahjong.Contracts.Wire.Envelope.Parser.ParseFrom(mutated[i]);
                if (field == "session")
                {
                    envelope.SessionId = "foreign-session";
                }
                else
                {
                    envelope.RoomId = "foreign-room";
                }

                mutated[i] = envelope.ToByteArray();
                changed = true;
                break;
            }

            Assert.IsTrue(changed, "publication mutated for " + field);
            Assert.IsFalse(
                C04PlayerCheatProbe.TryAssociateRaw(
                    sent, mutated, mark.RequestId, mark.CommandVersion, true, out _, out _, out _),
                "foreign publication " + field + " must not associate");
        }

        private static byte[][] CloneFrames(byte[][] frames)
        {
            var copy = new byte[frames.Length][];
            for (int i = 0; i < frames.Length; i++)
            {
                copy[i] = (byte[])frames[i].Clone();
            }

            return copy;
        }

        private void AddRawAction(
            string id,
            Receipt receipt,
            C04PhysicalSnapshot before,
            C04PhysicalSnapshot after,
            bool requirePublication)
        {
            Assert.IsTrue(
                C04PlayerCheatProbe.TryAssociateRaw(
                    _capture!.SentFrom(0),
                    _capture.ReceivedFrom(0),
                    receipt.RequestId,
                    receipt.CommandVersion,
                    requirePublication,
                    out byte[]? command,
                    out byte[]? typedReceipt,
                    out byte[]? publication),
                id + " producer association");
            _rawActions.Add(new C04RawExportAction
            {
                id = id,
                command = command!,
                receipt = typedReceipt!,
                publication = requirePublication ? publication : null,
                beforeSave = before.authoritySave,
                beforeCheat = before.cheatState,
                afterSave = after.authoritySave,
                afterCheat = after.cheatState
            });
        }

        private void ExportProducerSmoke(bool authorized)
        {
            byte[][] received = _capture!.ReceivedFrom(0);
            byte[]? welcome = null;
            for (int i = 0; i < received.Length; i++)
            {
                Mahjong.Contracts.Wire.WireDecodeResult decoded =
                    Mahjong.Contracts.Wire.WireCodec.Decode(received[i]);
                if (decoded.IsOk && decoded.Envelope != null &&
                    decoded.Envelope.MessageType == Mahjong.Contracts.Wire.MessageType.Welcome)
                {
                    welcome = received[i];
                    break;
                }
            }

            Assert.IsNotNull(welcome, "producer welcome frame");
            string packageFile = Path.Combine(
                Application.dataPath,
                "Plugins",
                "Mahjong",
                "Mahjong.LocalHost.dll");
            Assert.IsTrue(File.Exists(packageFile), "producer package file");
            string manifest = C04RawEvidenceExporter.WritePackageManifest(
                _producerSmokeRoot,
                "a234432e57efa790c40987d9720091d93bd270a8",
                packageFile);
            string manifestSha;
            using (var sha = System.Security.Cryptography.SHA256.Create())
            {
                manifestSha = BitConverter
                    .ToString(sha.ComputeHash(File.ReadAllBytes(manifest)))
                    .Replace("-", string.Empty);
            }
            string casePath = C04RawEvidenceExporter.Export(
                _producerSmokeRoot,
                "a234432e57efa790c40987d9720091d93bd270a8",
                manifestSha,
                welcome!,
                _capture.SentFrom(0),
                received,
                _rawActions,
                authorized);
            Debug.Log("C04_B_PRODUCER_SMOKE: " + casePath + " manifest=" + manifest);
        }

        private void AssertRawAssociation(string id, Receipt receipt, bool requirePublication)
        {
            Assert.IsTrue(
                C04PlayerCheatProbe.TryAssociateRaw(
                    _capture!.SentFrom(0),
                    _capture.ReceivedFrom(0),
                    receipt.RequestId,
                    receipt.CommandVersion,
                    requirePublication,
                    out byte[]? command,
                    out byte[]? typedReceipt,
                    out byte[]? publication),
                id + " exact raw association");
            Assert.IsNotNull(command, id + " command");
            Assert.IsNotNull(typedReceipt, id + " receipt");
            if (requirePublication)
            {
                Assert.IsNotNull(publication, id + " publication");
            }
            else
            {
                Assert.IsNull(publication, id + " negative must not claim publication");
            }
        }

        private void AssertSelectedDiscardHighlight(uint tileId, PlayerTableViewState view)
        {
            string buttonName;
            if (view.Own!.DrawnTileId == tileId)
            {
                buttonName = "DrawnTile";
            }
            else
            {
                int index = -1;
                for (int i = 0; i < view.Own.ClosedTiles.Count; i++)
                {
                    if (view.Own.ClosedTiles[i] == tileId)
                    {
                        index = i;
                        break;
                    }
                }

                Assert.GreaterOrEqual(index, 0, "selected discard entity is in hand");
                buttonName = "HandTile_" + index.ToString(System.Globalization.CultureInfo.InvariantCulture);
            }

            TMPro.TextMeshProUGUI text = FindButton(buttonName)
                .GetComponentInChildren<TMPro.TextMeshProUGUI>();
            Assert.IsNotNull(text, "discard tile text for " + buttonName);
            Assert.AreEqual(Color.yellow, text.color, "selected discard tile highlight");
        }

        private IEnumerator CaptureSnapshot()
        {
            _waitOk = false;
            _snapshot = null;
            Task<C04PhysicalSnapshot> task = _factory!.ReadPhysicalSnapshotAsync();
            yield return WaitTask(task, 15f);
            if (task.IsCompleted && !task.IsFaulted && !task.IsCanceled)
            {
                _snapshot = task.Result;
            }
        }

        private static Dictionary<uint, string> ParsePositions(string audit)
        {
            var result = new Dictionary<uint, string>();
            string[] lines = audit.Split('\n');
            for (int i = 0; i < lines.Length; i++)
            {
                string line = lines[i].Trim();
                if (line.Length == 0)
                {
                    continue;
                }

                string[] parts = line.Split('|');
                Assert.AreEqual(5, parts.Length, "physical audit line shape: " + line);
                Assert.AreEqual("tile", parts[0]);
                uint id = uint.Parse(parts[1], System.Globalization.CultureInfo.InvariantCulture);
                Assert.IsFalse(result.ContainsKey(id), "physical audit repeats entity " + id);
                result.Add(id, parts[2] + "|" + parts[3] + "|" + parts[4]);
            }

            return result;
        }

        private static void AssertOnlyExchange(
            Dictionary<uint, string> before,
            Dictionary<uint, string> after,
            uint first,
            uint second)
        {
            Assert.AreEqual(136, before.Count, "pre-exchange entity count");
            Assert.AreEqual(136, after.Count, "post-exchange entity count");
            Assert.AreEqual(before[second], after[first], "first entity takes second entity's exact slot");
            Assert.AreEqual(before[first], after[second], "second entity takes first entity's exact slot");
            foreach (KeyValuePair<uint, string> entry in before)
            {
                if (entry.Key == first || entry.Key == second)
                {
                    continue;
                }

                Assert.AreEqual(entry.Value, after[entry.Key], "unrelated entity " + entry.Key + " must not move");
            }
        }

        private static void Assert136(string audit)
        {
            Dictionary<uint, string> positions = ParsePositions(audit);
            Assert.AreEqual(136, positions.Count, "physical audit entity count");
            for (uint id = 0; id < 136; id++)
            {
                Assert.IsTrue(positions.ContainsKey(id), "physical audit is missing entity " + id);
            }
        }

        private sealed class DispatcherPump : MonoBehaviour
        {
            public MainThreadDispatcher? Dispatcher;

            private void Update()
            {
                Dispatcher?.Update(512, 16.0f);
            }
        }

        private sealed class Receipt
        {
            public string RequestId = string.Empty;
            public CommandKind Kind;
            public string Status = string.Empty;
            public string Reason = string.Empty;
            public string PayloadSha256 = string.Empty;
            public ulong CommandVersion;
        }
    }
}
