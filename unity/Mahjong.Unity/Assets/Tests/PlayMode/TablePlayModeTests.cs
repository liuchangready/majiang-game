#nullable enable
using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Reflection;
using System.Threading;
using System.Threading.Tasks;
using NUnit.Framework;
using TMPro;
using UnityEngine;
using UnityEngine.EventSystems;
using UnityEngine.TestTools;
using UnityEngine.UI;
using Mahjong.Client;
using Mahjong.Contracts.Wire;
using Mahjong.Unity.App;
using Mahjong.Unity.Table;
using Mahjong.Unity.UI;
using Mahjong.Unity.UI.Session;
using ProtocolRole = Mahjong.Contracts.ProtocolRole;
using RequestScope = Mahjong.Contracts.RequestScope;
using RequestScopeId = Mahjong.Contracts.RequestScopeId;
using RoomId = Mahjong.Contracts.RoomId;
using SessionId = Mahjong.Contracts.SessionId;
using ConnectionEpoch = Mahjong.Contracts.ConnectionEpoch;
using OwnerEpoch = Mahjong.Contracts.OwnerEpoch;
using BindingEpoch = Mahjong.Contracts.BindingEpoch;
using StreamBaseline = Mahjong.Contracts.StreamBaseline;
using StateVersion = Mahjong.Contracts.StateVersion;
using EventSeq = Mahjong.Contracts.EventSeq;
using StreamCursor = Mahjong.Contracts.StreamCursor;
using StreamVersion = Mahjong.Contracts.StreamVersion;
using ProjectionSeq = Mahjong.Contracts.ProjectionSeq;
using ProtocolConstants = Mahjong.Contracts.ProtocolConstants;
using ProtocolCommand = Mahjong.Contracts.ProtocolCommand;
using CommandKind = Mahjong.Contracts.CommandKind;
using RequestId = Mahjong.Contracts.RequestId;
using CommandPayloadFactory = Mahjong.Contracts.CommandPayloadFactory;
using ProtocolActionType = Mahjong.Contracts.ProtocolActionType;
using SleeveBloomChoice = Mahjong.Contracts.SleeveBloomChoice;
using ReceiptStatus = Mahjong.Contracts.ReceiptStatus;
using ReceiptLookupStatus = Mahjong.Contracts.ReceiptLookupStatus;
using IdempotencyKey = Mahjong.Contracts.IdempotencyKey;
using WireEventType = Mahjong.Contracts.Wire.EventType;

namespace Mahjong.Unity.Tests.PlayMode
{
    [TestFixture]
    public sealed class TablePlayModeTests
    {
        private Canvas? _canvas;
        private TablePresenter? _presenter;
        private PlayModeScriptedTableChannel? _channel;
        private InMemoryOutboxStore? _outbox;
        private TableSession? _session;
        private TableSessionOperationQueue? _queue;
        private SessionCoordinator? _coordinator;
        private MainThreadDispatcher? _dispatcher;
        private MockNavigation? _mockNav;

        [SetUp]
        public void SetUp()
        {
            UiThemeProvider.EnsureLineBreakingRules();
            UiInputLifecycle.ResetForTest();
            _mockNav = new MockNavigation();
        }

        [UnityTearDown]
        public IEnumerator TearDown()
        {
            if (_coordinator != null)
            {
                Task<ShutdownResult> shutdown = _coordinator.ShutdownAsync("TEST_TEARDOWN");
                float deadline = Time.realtimeSinceStartup + 15f;
                while (!shutdown.IsCompleted && Time.realtimeSinceStartup < deadline)
                {
                    _dispatcher?.Update();
                    yield return null;
                }
                Assert.IsTrue(shutdown.IsCompleted, "The previous test session must finish shutdown before another test binds.");
                if (shutdown.IsFaulted) throw shutdown.Exception!;
            }
        }

        private static void CaptureScreen(string fileName, int width = 1280, int height = 720)
        {
            TestScreenshotHelper.CaptureFrame(fileName, width, height);
        }

        private IEnumerator LoadAndBindTableSceneAsync(bool hasDecision = true, Action<PlayerSnapshot>? configureBaseline = null)
        {
            var root = AppRoot.EnsureInitialized(new AppConfig());
            var loadTask = root.Router.LoadAsync(SceneId.Table);
            while (!loadTask.IsCompleted)
            {
                yield return null;
            }
            Assert.IsTrue(loadTask.Result, "Failed to load Table scene");
            yield return null;
            Canvas.ForceUpdateCanvases();

            _presenter = UnityEngine.Object.FindFirstObjectByType<TablePresenter>();
            Assert.IsNotNull(_presenter, "TablePresenter must exist in Table scene");
            _canvas = _presenter!.GetComponentInParent<Canvas>();
            Assert.IsNotNull(_canvas, "Canvas must exist");

            // Setup real client network stack
            _channel = new PlayModeScriptedTableChannel();
            _outbox = new InMemoryOutboxStore();
            _session = new TableSession(_channel, _outbox, new TableSessionOptions());
            _queue = new TableSessionOperationQueue(_session);
            _dispatcher = root.Dispatcher;
            _coordinator = new SessionCoordinator(_session, _queue, _channel, _dispatcher, new AppConfig(), generation: 1);

            _ = _queue.OpenAsync(new TableSessionOpenRequest("ticket_1", "client_1"), CancellationToken.None);
            while (_session.State != TableConnectionState.Handshaking) yield return null;

            var welcome = PlayModeScriptedTableChannel.CreateWelcome("session_table_1", "room_table_1", Role.Player, 0, bindingEpoch: 1);
            _channel.EnqueueEnvelope(welcome);
            var pump = _session.PumpOnceAsync(CancellationToken.None);
            while (!pump.IsCompleted) yield return null;

            var syncCorrelationId = _channel.SentEnvelopes[_channel.SentEnvelopes.Count - 1].CorrelationId;
            var sync = CreatePlayerBaselineEnvelope("session_table_1", "room_table_1", 0, correlationId: syncCorrelationId, hasDecision: hasDecision);
            configureBaseline?.Invoke(sync.SyncResponse.Player);
            _channel.EnqueueEnvelope(sync);
            pump = _session.PumpOnceAsync(CancellationToken.None);
            while (!pump.IsCompleted) yield return null;

            Assert.AreEqual(TableConnectionState.Ready, _session.State, "Session must reach Ready state after sync");

            _presenter.Bind(_coordinator, _mockNav, _coordinator, () => _mockNav!.OpenSettlement());

            for (int i = 0; i < 30 && (_presenter.LatestView == null || !_presenter.LatestView.Identity.IsPrivateAuthorized); i++)
            {
                _dispatcher.Update();
                yield return null;
            }

            Canvas.ForceUpdateCanvases();
        }

        [UnityTest]
        public IEnumerator TurnCountdown_ShowsTurnTimeBeforeSpendingRoundReserve()
        {
            yield return LoadAndBindTableSceneAsync();
            var label = FormalField<TextMeshProUGUI>("_turnCountdownText");
            var active = CreatePlayerPushEnvelope().PlayerUpdate.Snapshot;
            active.PrivateView.Decision.DeadlineRemainingMs = 24_000;
            active.PublicView.Clocks.Add(new ClockView
            {
                DecisionSeat = 0, DeadlineRemainingMs = 24_000, ReserveRemainingMs = 20_000
            });
            _presenter!.OnSessionViewChanged(this, FormalProbeView(active));
            var update = typeof(TablePresenter).GetMethod("UpdateCountdown", BindingFlags.NonPublic | BindingFlags.Instance)!;
            update.Invoke(_presenter, null);
            StringAssert.IsMatch(@"^本回合 (4\.0|3\.[89])秒  \|  本局储备 20\.0秒$", label.text);

            var reserve = CreatePlayerPushEnvelope(stateVersion: 3, eventSeq: 103, projectionSeq: 3).PlayerUpdate.Snapshot;
            reserve.PrivateView.Decision.DeadlineRemainingMs = 17_000;
            reserve.PublicView.Clocks.Add(new ClockView
            {
                DecisionSeat = 0, DeadlineRemainingMs = 17_000, ReserveRemainingMs = 20_000
            });
            _presenter.OnSessionViewChanged(this, FormalProbeView(reserve));
            update.Invoke(_presenter, null);
            StringAssert.IsMatch(@"^本回合 0\.0秒  \|  本局储备 (17\.0|16\.[89])秒$", label.text);
        }

        private SessionViewState FormalProbeView(PlayerSnapshot snap, bool baseline = false, TableConnectionState state = TableConnectionState.Ready)
        {
            return new SessionViewState(1, state, _session!.Binding, snap, null, null, null, null, baseline);
        }

        private static Envelope CreatePlayerBaselineEnvelope(
            string sessionId = "session_table_1",
            string roomId = "room_table_1",
            int seatId = 0,
            ulong stateVersion = 1,
            ulong eventSeq = 101,
            bool hasDecision = true,
            string? correlationId = null)
        {
            var snap = new PlayerSnapshot
            {
                SessionId = sessionId,
                RoundId = "round_1",
                StateVersion = stateVersion,
                EventSeq = eventSeq,
                Cursor = new Mahjong.Contracts.Wire.StreamCursor { StreamVersion = 1, ProjectionSeq = 1 },
                PublicView = new PublicMatchView
                {
                    Board = new PublicBoardView
                    {
                        WallRemaining = 68,
                        Phase = GamePhase.Discard,
                        RoundWind = 0,
                        RoundNumber = 1,
                        Honba = 0,
                        RiichiSticks = 0,
                        DealerSeat = 0,
                        CurrentSeat = 0,
                        LastDiscard = new DiscardView { TileId = 36, TurnNumber = 1, Tsumogiri = true }
                    },
                    Session = new PublicSessionSummary { Finished = false },
                    SettlementRoundId = string.Empty
                },
                PrivateView = new PlayerPrivateView
                {
                    Seat = seatId,
                    Control = new PlayerControlView
                    {
                        ControlEpoch = 1,
                        ControlledByComputer = false,
                        ControlVersion = 1
                    },
                    Cheat = new PrivateCheatView
                    {
                        CheatPoints = 100,
                        TileMark = new TileMarkView
                        {
                            SelectableTileIds = { 0, 2, 4, 6, 8, 10, 12, 14 }
                        },
                        Preparation = new ShufflePreparationView
                        {
                            Target = 0,
                            SeeThrough = false,
                            SeeThroughEnabled = true,
                            SeeThroughCost = 10,
                            DeadlineRemainingMs = 15000
                        }
                    }
                }
            };

            // Dora indicators: 5万 (16), 1筒 (72)
            snap.PublicView.Board.DoraIndicators.Add(16);
            snap.PublicView.Board.DoraIndicators.Add(72);

            // 4 Players
            for (int i = 0; i < 4; i++)
            {
                snap.PublicView.Board.Players.Add(new PlayerPublicView
                {
                    Seat = i,
                    HandCount = 13,
                    Riichi = i == 2
                });
                snap.PublicView.Board.Scores.Add(new ScoreView
                {
                    Seat = i,
                    Score = 25000
                });
            }

            snap.PublicView.Board.Players[1].Discards.Add(new DiscardView { TileId = 36, Tsumogiri = true });
            snap.PublicView.Board.Players[2].Discards.Add(new DiscardView { TileId = 40, RiichiDiscard = true });
            snap.PublicView.Board.Players[3].Melds.Add(new MeldView
            {
                Type = MeldType.Chi,
                FromSeat = 2,
                CalledTileId = 0,
                TileIds = { 0, 4, 8 }
            });
            snap.PublicView.Board.Players[3].ConcealedMelds.Add(new ConcealedMeldView
            {
                Type = MeldType.ClosedKan,
                TileCount = 4,
                FromSeat = -1
            });

            for (uint t = 0; t < 13; t++)
            {
                snap.PrivateView.ClosedTiles.Add(t * 2);
            }
            snap.PrivateView.DrawnTileId = 26;
            snap.PrivateView.SleeveTiles.Add(124);

            if (hasDecision)
            {
                snap.PrivateView.Decision = new DecisionView
                {
                    DecisionId = "decision_live_1",
                    ControlEpoch = 1,
                    DeadlineRemainingMs = 18000
                };
                snap.PrivateView.Decision.Actions.Add(new LegalActionView
                {
                    ActionType = 4, // DiscardTile
                    OptionId = "discard_0",
                    TileIds = { 0 }
                });
                snap.PrivateView.Decision.Actions.Add(new LegalActionView
                {
                    ActionType = 9, // Tsumo
                    OptionId = "tsumo_win"
                });
                snap.PrivateView.Decision.Actions.Add(new LegalActionView
                {
                    ActionType = 8, // Riichi
                    OptionId = "riichi_decl"
                });
                snap.PrivateView.Decision.Actions.Add(new LegalActionView
                {
                    ActionType = 11, // Pass
                    OptionId = "pass_choice"
                });
            }

            return new Envelope
            {
                ProtocolMajor = ProtocolConstants.Major,
                ProtocolMinor = ProtocolConstants.Minor,
                RulesetVersion = ProtocolConstants.RulesetVersion,
                ProjectionVersion = ProtocolConstants.ProjectionVersion,
                MessageType = MessageType.SyncResponse,
                CorrelationId = correlationId ?? string.Empty,
                SessionId = sessionId,
                RoomId = roomId,
                SeatId = seatId,
                BindingEpoch = 1,
                SyncResponse = new SyncResponse
                {
                    Target = SyncTarget.PlayerStream,
                    IsFullSnapshot = true,
                    Player = snap,
                    StateVersion = stateVersion,
                    EventSeq = eventSeq
                }
            };
        }

        private static Envelope CreatePlayerPushEnvelope(
            string sessionId = "session_table_1",
            string roomId = "room_table_1",
            int seatId = 0,
            ulong stateVersion = 2,
            ulong eventSeq = 102,
            ulong projectionSeq = 2,
            bool isFullSnapshot = false,
            bool hasDecision = true)
        {
            var syncEnv = CreatePlayerBaselineEnvelope(sessionId, roomId, seatId, stateVersion, eventSeq, hasDecision);
            var playerSnap = syncEnv.SyncResponse.Player;
            playerSnap.Cursor = new Mahjong.Contracts.Wire.StreamCursor { StreamVersion = 1, ProjectionSeq = projectionSeq };

            return new Envelope
            {
                ProtocolMajor = ProtocolConstants.Major,
                ProtocolMinor = ProtocolConstants.Minor,
                RulesetVersion = ProtocolConstants.RulesetVersion,
                ProjectionVersion = ProtocolConstants.ProjectionVersion,
                MessageType = MessageType.PlayerUpdate,
                SessionId = sessionId,
                RoomId = roomId,
                SeatId = seatId,
                BindingEpoch = 1,
                CorrelationId = string.Empty,
                PlayerUpdate = new PlayerUpdate
                {
                    Snapshot = playerSnap,
                    FromCursor = isFullSnapshot ? null : new Mahjong.Contracts.Wire.StreamCursor { StreamVersion = 1, ProjectionSeq = projectionSeq - 1 },
                    Cursor = new Mahjong.Contracts.Wire.StreamCursor { StreamVersion = 1, ProjectionSeq = projectionSeq },
                    IsFullSnapshot = isFullSnapshot
                }
            };
        }

        // =========================================================================
        // Formalized Review Probes (ProbeReview01 - ProbeReview11)
        // =========================================================================

        [UnityTest]
        public IEnumerator ProbeReview01_SentWithoutReceipt_MustKeepCanonicalPendingAndPreventResubmit()
        {
            yield return LoadAndBindTableSceneAsync();
            _presenter!.OnHandTileClicked(0);
            _presenter.OnDiscardButtonClicked();
            for (int i = 0; i < 25; i++) yield return null;
            int before = GetUnresolvedOutboxCount();
            _presenter.OnHandTileClicked(0);
            _presenter.OnDiscardButtonClicked();
            for (int i = 0; i < 25; i++) yield return null;
            Assert.AreEqual(1, before);

            Assert.AreEqual(1, GetUnresolvedOutboxCount(), "same decision must keep original request id until receipt");
            Assert.IsNotNull(_presenter.InteractionState.Pending, "transport Sent is not a receipt");
        }

        [UnityTest]
        public IEnumerator ProbeReview02_NextRoundDoubleClick_MustSubmitOnce()
        {
            yield return LoadAndBindTableSceneAsync();
            var snap = CreatePlayerBaselineEnvelope(stateVersion: 2, hasDecision: false).SyncResponse.Player;
            snap.PublicView.Board.Phase = GamePhase.RoundEnd;
            snap.PublicView.SettlementRoundId = "round_1";
            _presenter!.OnSessionViewChanged(this, FormalProbeView(snap, true));
            var next = _presenter.GetComponentsInChildren<Button>(true);
            foreach (var b in next) if (b.name == "NextRoundButton") { b.onClick.Invoke(); b.onClick.Invoke(); }
            for (int i = 0; i < 25; i++) yield return null;
            Assert.AreEqual(1, GetUnresolvedOutboxCount(), "next-round buttons must use pending gate");
        }

        [UnityTest]
        public IEnumerator ProbeReview03_StaleSnapshot_MustNotReplaceDisplayedConfirmedState()
        {
            yield return LoadAndBindTableSceneAsync();
            var newer = CreatePlayerBaselineEnvelope(stateVersion: 10).SyncResponse.Player;
            newer.Cursor.ProjectionSeq = 10;
            newer.PublicView.Board.WallRemaining = 42;
            _presenter!.OnSessionViewChanged(this, FormalProbeView(newer));
            _presenter.OnSessionViewChanged(this, FormalProbeView(CreatePlayerBaselineEnvelope().SyncResponse.Player));
            Assert.AreEqual(10UL, _presenter.LatestView!.Identity.StateVersion, "rejected view must not render");
            Assert.AreEqual(42u, _presenter.LatestView.Board.WallRemaining);
        }

        [UnityTest]
        public IEnumerator ProbeReview04_PrivateAuthorizationLost_MustCloseAndScrubPrivateDialog()
        {
            yield return LoadAndBindTableSceneAsync();
            var snap = CreatePlayerBaselineEnvelope(stateVersion: 2).SyncResponse.Player;
            snap.PrivateView.Cheat.SleeveBloom = new SleeveBloomView
            {
                OfferId = "private_offer",
                Mode = "IMMEDIATE",
                DrawKind = SleeveBloomDrawKind.Normal,
                FirstTileId = 124,
                SecondTileId = 132,
                HasDeadline = true,
                DeadlineRemainingMs = 10000
            };
            _presenter!.OnSessionViewChanged(this, FormalProbeView(snap));
            _presenter.OpenSleeveBloomDialog();
            _presenter.OnSessionViewChanged(this, FormalProbeView(snap, false, TableConnectionState.Closed));
            Assert.IsFalse(_presenter.LatestView!.Identity.IsPrivateAuthorized);
            var dialog = _presenter.transform.Find("SleeveBloomDialog");
            Assert.IsNotNull(dialog);
            Assert.IsFalse(dialog!.gameObject.activeInHierarchy, "private sleeve cards still visible after auth loss");
        }

        [UnityTest]
        public IEnumerator ProbeReview05_ClearAll_MustClearHandAndSeatPrivateText()
        {
            yield return LoadAndBindTableSceneAsync();
            _presenter!.ClearAll();
            foreach (var b in _presenter.GetComponentsInChildren<Button>())
                Assert.IsFalse(b.name.StartsWith("HandTile_"), "old private hand buttons still visible after clear");
        }

        [UnityTest]
        public IEnumerator ProbeReview06_MultipleChiCandidates_MustAllowChoiceBeforeSubmitting()
        {
            yield return LoadAndBindTableSceneAsync();
            var snap = CreatePlayerBaselineEnvelope(stateVersion: 2).SyncResponse.Player;
            snap.PrivateView.Decision.Actions.Clear();
            snap.PrivateView.Decision.Actions.Add(new LegalActionView { ActionType = 5, OptionId = "chi_A", TileIds = { 0, 4 } });
            snap.PrivateView.Decision.Actions.Add(new LegalActionView { ActionType = 5, OptionId = "chi_B", TileIds = { 4, 8 } });
            _presenter!.OnSessionViewChanged(this, FormalProbeView(snap));
            foreach (var b in _presenter.GetComponentsInChildren<Button>(true)) if (b.name == "ChiButton") b.onClick.Invoke();
            for (int i = 0; i < 25; i++) yield return null;
            Assert.AreEqual(0, GetUnresolvedOutboxCount(), "must present both chi candidates for explicit selection");
        }

        [UnityTest]
        public IEnumerator ProbeReview07_BaselineReset_MustCancelCurrentlyDisplayedPrivateAnimation()
        {
            yield return LoadAndBindTableSceneAsync();
            var next = CreatePlayerBaselineEnvelope(stateVersion: 2).SyncResponse.Player;
            next.Cursor.ProjectionSeq = 2;
            next.PrivateView.DrawnTileId = 128;
            _presenter!.OnSessionViewChanged(this, FormalProbeView(next));
            typeof(TablePresenter).GetMethod("UpdateAnimationBanner", BindingFlags.NonPublic | BindingFlags.Instance)!.Invoke(_presenter, null);
            var field = typeof(TablePresenter).GetField("_animationBannerText", BindingFlags.NonPublic | BindingFlags.Instance)!;
            var text = (TextMeshProUGUI)field.GetValue(_presenter);
            Assert.IsTrue(text.gameObject.activeSelf, "probe requires active confirmed animation");
            _presenter.OnSessionViewChanged(this, FormalProbeView(next, true));
            Assert.IsFalse(text.gameObject.activeSelf, "old displayed animation must stop on baseline");
        }

        [UnityTest]
        public IEnumerator ProbeReview08_RealPointerTileMarkConfirmation_MustSubmit()
        {
            yield return LoadAndBindTableSceneAsync();
            UiInputLifecycle.ResetForTest();
            _presenter!.OpenTileMarkDialog();
            for (int i = 0; i < 3; i++) _presenter.OnHandTileClicked(i);
            var button = Array.Find(_presenter.GetComponentsInChildren<Button>(true), b => b.name == "ConfirmTileMarkButton");
            Assert.IsNotNull(button);
            var evt = new PointerEventData(EventSystem.current)
            {
                button = PointerEventData.InputButton.Left,
                pointerId = -1,
                position = new Vector2(640, 360)
            };
            ExecuteEvents.Execute(button!.gameObject, evt, ExecuteEvents.pointerDownHandler);
            ExecuteEvents.Execute(button.gameObject, evt, ExecuteEvents.pointerUpHandler);
            ExecuteEvents.Execute(button.gameObject, evt, ExecuteEvents.pointerClickHandler);
            for (int i = 0; i < 25; i++) yield return null;
            Assert.AreEqual(1, GetUnresolvedOutboxCount(), "real pointer confirmation must reach client outbox");
        }

        [UnityTest]
        public IEnumerator ProbeReview09_PausedPointerDiscard_MustNotSubmit()
        {
            yield return LoadAndBindTableSceneAsync();
            UiInputLifecycle.ResetForTest();
            _presenter!.OnHandTileClicked(0);
            UiInputLifecycle.Instance.OnPause();
            var button = Array.Find(_presenter.GetComponentsInChildren<Button>(true), b => b.name == "DiscardButton");
            var evt = new PointerEventData(EventSystem.current)
            {
                button = PointerEventData.InputButton.Left,
                pointerId = -1
            };
            ExecuteEvents.Execute(button!.gameObject, evt, ExecuteEvents.pointerClickHandler);
            for (int i = 0; i < 25; i++) yield return null;
            UiInputLifecycle.Instance.OnResume();
            Assert.AreEqual(0, GetUnresolvedOutboxCount(), "paused input must be rejected by table buttons");
        }

        [UnityTest]
        public IEnumerator ProbeReview10_SinkGenerationMismatch_MustRejectOldViewCommand()
        {
            yield return LoadAndBindTableSceneAsync();
            _presenter!.Bind(new ProbeGenerationSink(_coordinator!), _mockNav, _coordinator);
            _presenter.OnHandTileClicked(0);
            _presenter.OnDiscardButtonClicked();
            for (int i = 0; i < 25; i++) yield return null;
            Assert.AreEqual(0, GetUnresolvedOutboxCount(), "old view generation must not submit to new sink generation");
        }

        private sealed class ProbeGenerationSink : ITableCommandSink
        {
            private readonly ITableCommandSink _sink;
            public ProbeGenerationSink(ITableCommandSink sink) { _sink = sink; }
            public bool CanSubmit => _sink.CanSubmit;
            public long Generation => _sink.Generation + 1;
            public Task<CommandSubmission> SubmitAsync(ProtocolCommand c, CancellationToken t) => _sink.SubmitAsync(c, t);
            public event EventHandler<TableReceiptResolvedEventArgs>? ReceiptResolved
            {
                add => _sink.ReceiptResolved += value;
                remove => _sink.ReceiptResolved -= value;
            }
        }

        [UnityTest]
        public IEnumerator ProbeReview11_SleeveOfferChanged_MustNotSubmitChoiceFromOldDialog()
        {
            yield return LoadAndBindTableSceneAsync();
            UiInputLifecycle.ResetForTest();
            var snap = CreatePlayerBaselineEnvelope(stateVersion: 2).SyncResponse.Player;
            snap.PrivateView.Cheat.SleeveBloom = new SleeveBloomView
            {
                OfferId = "offer_old",
                Mode = "IMMEDIATE",
                DrawKind = SleeveBloomDrawKind.Normal,
                FirstTileId = 124,
                SecondTileId = 132,
                HasDeadline = true,
                DeadlineRemainingMs = 10000
            };
            _presenter!.OnSessionViewChanged(this, FormalProbeView(snap));
            _presenter.OpenSleeveBloomDialog();
            snap.StateVersion = 3; snap.Cursor.ProjectionSeq = 3;
            snap.PrivateView.Cheat.SleeveBloom.OfferId = "offer_new";
            snap.PrivateView.Cheat.SleeveBloom.FirstTileId = 108;
            _presenter.OnSessionViewChanged(this, FormalProbeView(snap));
            var button = Array.Find(_presenter.GetComponentsInChildren<Button>(true), b => b.name == "SleeveStoreButton");
            Assert.IsNotNull(button);
            if (button!.gameObject.activeInHierarchy) button.onClick.Invoke();
            for (int i = 0; i < 25; i++) yield return null;
            Assert.AreEqual(0, GetUnresolvedOutboxCount(), "old offer dialog must close before new offer can be explicitly selected");
        }

        // =========================================================================
        // Official End-to-End Steps and Screenshot Baselines (Step01 - Step10)
        // =========================================================================

        [UnityTest]
        public IEnumerator Step01_RealBaseline_FourSeats_DiscardsMelds_Dora_AndCaptureScreenshot()
        {
            yield return LoadAndBindTableSceneAsync();

            Assert.IsNotNull(_presenter!.LatestView, "PlayerTableViewState must be projected");
            Assert.IsTrue(_presenter.LatestView!.Identity.IsPrivateAuthorized, "Private must be authorized");
            Assert.AreEqual(0, _presenter.LatestView.Identity.Seat);
            Assert.AreEqual(68u, _presenter.LatestView.Board.WallRemaining);

            CaptureScreen("01_table_four_seats_baseline.png");
        }

        [UnityTest]
        public IEnumerator Step02_RealClick_CandidateInteraction_And_OutboxSubmission()
        {
            yield return LoadAndBindTableSceneAsync();

            _presenter!.OnHandTileClicked(0);
            yield return null;

            Assert.IsTrue(_presenter.InteractionState.Selection.HasSelection, "Hand tile selection active");

            int outboxBefore = GetUnresolvedOutboxCount();
            _presenter.OnDiscardButtonClicked();
            for (int i = 0; i < 30 && GetUnresolvedOutboxCount() == outboxBefore; i++)
            {
                yield return null;
            }

            int outboxAfter = GetUnresolvedOutboxCount();
            Assert.AreEqual(outboxBefore + 1, outboxAfter, "Canonical outbox command must be persisted upon submission");

            CaptureScreen("02_candidate_interaction_tsumo_discard.png");
        }

        [UnityTest]
        public IEnumerator Step03_RepeatedClicks_And_StaleDecision_Rejection()
        {
            yield return LoadAndBindTableSceneAsync();

            _presenter!.OnHandTileClicked(0);
            _presenter.OnDiscardButtonClicked();
            for (int i = 0; i < 30 && GetUnresolvedOutboxCount() == 0; i++)
            {
                yield return null;
            }

            Assert.IsNotNull(_presenter.InteractionState.Pending, "Pending intent must be active");
            int outboxBefore = GetUnresolvedOutboxCount();
            Assert.AreEqual(1, outboxBefore, "First command must be persisted in outbox");

            _presenter.OnDiscardButtonClicked();
            yield return null;

            int outboxAfter = GetUnresolvedOutboxCount();
            Assert.AreEqual(outboxBefore, outboxAfter, "Repeated click must not create second outbox entry (AlreadyPending)");

            var staleCandidate = new PlayerLegalActionState(99, PlayerActionKind.DeclareChi, 5, "stale_option", Array.Empty<uint>(), "round_stale", "decision_stale", 1UL);
            var staleOutcome = _presenter.InteractionState.SelectAction(staleCandidate);
            Assert.IsFalse(staleOutcome.Accepted, "Stale action candidate must be rejected");
        }

        [UnityTest]
        public IEnumerator Step04_Cheat_TileMark_PrimaryAndSecondarySelection()
        {
            yield return LoadAndBindTableSceneAsync();

            _presenter!.OpenTileMarkDialog();

            _presenter.OnHandTileClicked(0);
            _presenter.OnHandTileClicked(1);
            _presenter.OnHandTileClicked(2);
            _presenter.OnHandTileClicked(3);

            CaptureScreen("03_cheat_tilemark_primary_secondary.png");

            int outboxBefore = GetUnresolvedOutboxCount();
            _presenter.OnConfirmTileMarkClicked();
            for (int i = 0; i < 30 && GetUnresolvedOutboxCount() == outboxBefore; i++)
            {
                yield return null;
            }

            int outboxAfter = GetUnresolvedOutboxCount();
            Assert.AreEqual(outboxBefore + 1, outboxAfter, "TileMark canonical command must be persisted to outbox");
        }

        [UnityTest]
        public IEnumerator Step05_Cheat_SleeveBloom_OfferChoice()
        {
            yield return LoadAndBindTableSceneAsync();

            var offerEnv = CreatePlayerPushEnvelope("session_table_1", "room_table_1", 0, 2, 102, 2, false, true);
            offerEnv.PlayerUpdate.Snapshot.PrivateView.Cheat.SleeveBloom = new SleeveBloomView
            {
                OfferId = "sleeve_offer_1",
                Mode = "IMMEDIATE",
                DrawKind = SleeveBloomDrawKind.Normal,
                FirstTileId = 0,
                SecondTileId = 4,
                HasDeadline = true,
                DeadlineRemainingMs = 10000
            };

            _channel!.EnqueueEnvelope(offerEnv);
            var pump = _session!.PumpOnceAsync(CancellationToken.None);
            while (!pump.IsCompleted) yield return null;
            for (int i = 0; i < 10; i++)
            {
                _dispatcher!.Update();
                yield return null;
            }

            _presenter!.OpenSleeveBloomDialog();

            CaptureScreen("04_cheat_sleeve_bloom_choice.png");

            int outboxBefore = GetUnresolvedOutboxCount();
            _presenter.OnSleeveChoiceClicked("SWAP");
            for (int i = 0; i < 30 && GetUnresolvedOutboxCount() == outboxBefore; i++)
            {
                yield return null;
            }

            int outboxAfter = GetUnresolvedOutboxCount();
            Assert.AreEqual(outboxBefore + 1, outboxAfter, "Sleeve choice must be persisted to outbox");
        }

        [UnityTest]
        public IEnumerator Step06_Cheat_BeamSwap_SlotSelection()
        {
            yield return LoadAndBindTableSceneAsync();

            var beamEnv = CreatePlayerPushEnvelope("session_table_1", "room_table_1", 0, 3, 103, 2, false, true);
            beamEnv.PlayerUpdate.Snapshot.PrivateView.Cheat.BeamSwap = new BeamSwapView
            {
                OfferId = "beam_offer_1",
                HasDeadline = true,
                DeadlineRemainingMs = 10000
            };
            beamEnv.PlayerUpdate.Snapshot.PrivateView.Cheat.BeamSwap.SelectableHandTileIds.Add(0);
            beamEnv.PlayerUpdate.Snapshot.PrivateView.Cheat.BeamSwap.Candidates.Add(new BeamSwapCandidateView
            {
                Slot = 0,
                TileId = 36,
                SlotKind = BeamSwapSlotKind.Wall,
                SlotIndex = 0
            });
            beamEnv.PlayerUpdate.Snapshot.PrivateView.Cheat.BeamSwap.Candidates.Add(new BeamSwapCandidateView
            {
                Slot = 1,
                TileId = 40,
                SlotKind = BeamSwapSlotKind.DeadWall,
                SlotIndex = 1
            });

            _channel!.EnqueueEnvelope(beamEnv);
            var pump = _session!.PumpOnceAsync(CancellationToken.None);
            while (!pump.IsCompleted) yield return null;
            for (int i = 0; i < 10; i++)
            {
                _dispatcher!.Update();
                yield return null;
            }

            _presenter!.OpenBeamSwapDialog();

            CaptureScreen("05_cheat_beam_swap_slots.png");

            int outboxBefore = GetUnresolvedOutboxCount();
            _presenter.OnKeepBeamOriginalClicked();
            for (int i = 0; i < 30 && GetUnresolvedOutboxCount() == outboxBefore; i++)
            {
                yield return null;
            }

            int outboxAfter = GetUnresolvedOutboxCount();
            Assert.AreEqual(outboxBefore + 1, outboxAfter, "Beam keep original choice must be persisted to outbox");
        }

        [UnityTest]
        public IEnumerator Step07_StackingPreparation_AndCountdown()
        {
            yield return LoadAndBindTableSceneAsync();

            _presenter!.OpenPreparationDialog();

            CaptureScreen("06_stacking_preparation.png");

            _presenter.OnCancelPreparationClicked();
            _presenter.OnHandTileClicked(6);
            yield return null;

            CaptureScreen("07_countdown_and_control.png");
        }

        [UnityTest]
        public IEnumerator LiteMatch_TableAutomaticallyOpensConfirmedSettlementOnce()
        {
            LocalLiteRunContext.Initialize(Path.Combine(Application.temporaryCachePath,
                "lite-table-settlement-" + Guid.NewGuid().ToString("N")), "test", "test", "test");
            try
            {
                yield return LoadAndBindTableSceneAsync();
                var navigation = new RecordingAutoSettlementNavigation();
                _presenter!.Bind(_coordinator, navigation, _coordinator, navigation.OpenSettlement);
                yield return null;
                Assert.AreEqual(0, navigation.AutomaticOpens, "An active hand must remain on the table.");

                var snapshot = CreatePlayerBaselineEnvelope(stateVersion: 4, eventSeq: 104, hasDecision: false).SyncResponse.Player;
                snapshot.PublicView.Board.Phase = GamePhase.RoundEnd;
                snapshot.PublicView.SettlementRoundId = "round_1";
                var state = FormalProbeView(snapshot);
                _presenter.OnSessionViewChanged(this, state);
                yield return null;
                Assert.AreEqual(1, navigation.AutomaticOpens);
                Assert.AreEqual("round_1", navigation.OpenedRoundId);

                _presenter.OnSessionViewChanged(this, state);
                yield return null;
                Assert.AreEqual(1, navigation.AutomaticOpens);
            }
            finally { LocalLiteRunContext.ResetForTest(); }
        }

        [UnityTest]
        public IEnumerator Step08_Reconnect_BaselineReset_And_SettlementNavigation()
        {
            yield return LoadAndBindTableSceneAsync();

            var resetEnv = CreatePlayerPushEnvelope("session_table_1", "room_table_1", 0, 4, 104, 2, isFullSnapshot: true, hasDecision: true);
            resetEnv.PlayerUpdate.Snapshot.PublicView.SettlementRoundId = string.Empty;

            _channel!.EnqueueEnvelope(resetEnv);
            var pump = _session!.PumpOnceAsync(CancellationToken.None);
            while (!pump.IsCompleted) yield return null;
            for (int i = 0; i < 10; i++)
            {
                _dispatcher!.Update();
                yield return null;
            }

            Assert.IsFalse(_presenter!.InteractionState.Selection.HasSelection);

            CaptureScreen("08_reconnect_baseline_reset.png");

            var settleEnv = CreatePlayerPushEnvelope("session_table_1", "room_table_1", 0, 5, 105, 3, isFullSnapshot: true, hasDecision: false);
            settleEnv.PlayerUpdate.Snapshot.PublicView.SettlementRoundId = "round_1";
            settleEnv.PlayerUpdate.Snapshot.PublicView.Board.Phase = GamePhase.RoundEnd;

            _channel.EnqueueEnvelope(settleEnv);
            pump = _session.PumpOnceAsync(CancellationToken.None);
            while (!pump.IsCompleted) yield return null;
            for (int i = 0; i < 10; i++)
            {
                _dispatcher!.Update();
                yield return null;
            }

            CaptureScreen("09_settlement_navigation.png");

            _presenter.OnViewSettlementClicked();
            Assert.IsTrue(_mockNav!.SettlementOpened, "Settlement navigation callback must be invoked");
        }

        [UnityTest]
        public IEnumerator Step09_MultiAspect_Ultrawide21x9_TextBoundsFit()
        {
            yield return LoadAndBindTableSceneAsync();

            TestScreenshotHelper.AssertAllActiveTextCornersAndHeightsFitViewports(_canvas!);

            CaptureScreen("10_table_21x9_ultrawide.png", 2560, 1080);
            yield return null;
        }

        [UnityTest]
        public IEnumerator R6FormalProbe01_MissingOwnerControlMustRejectInputBeforeOutbox()
        {
            yield return LoadAndBindTableSceneAsync();

            var missingOwnerControl = CreatePlayerBaselineEnvelope(stateVersion: 2).SyncResponse.Player;
            missingOwnerControl.PrivateView.Control = null;
            _presenter!.OnSessionViewChanged(this, FormalProbeView(missingOwnerControl));
            _presenter.OnHandTileClicked(0);
            _presenter.OnDiscardButtonClicked();
            for (int i = 0; i < 10; i++) yield return null;
            Assert.AreEqual(0, GetUnresolvedOutboxCount(), "a private snapshot without authoritative owner control must remain fail-closed");
        }

        [UnityTest]
        public IEnumerator Step10_NegativeMatrix_UnknownRedraw_GenerationClosed_PrivateAuthSwitch_TimeoutInput()
        {
            yield return LoadAndBindTableSceneAsync();

            _presenter!.OnHandTileClicked(0);
            _presenter.OnDiscardButtonClicked();
            for (int i = 0; i < 30 && _presenter.InteractionState.Pending == null; i++)
            {
                yield return null;
            }

            string pendingReqId = _presenter.InteractionState.Pending.Intent.Command.RequestId.Value;

            // Inject real Wire receipt with Unknown / NeedsReconciliation through SessionViewState
            var unknownSnapshot = new PendingCommandSnapshot(
                new IdempotencyKey("user_seat_0", new RequestScopeId("session_table_1:seat:0"), new RequestId(pendingReqId)),
                CommandKind.SubmitAction,
                digestSha256: "test_digest",
                payloadLength: 16,
                handedToTransport: true,
                deliveryUnknown: true,
                needsReconciliation: true,
                lastLookup: ReceiptLookupStatus.Unknown,
                lastReceipt: ReceiptStatus.Unknown,
                queryInFlight: false);

            var cur = _coordinator!.Current;
            var binding = PlayModeScriptedTableChannel.CreateBinding("session_table_1", "room_table_1", ProtocolRole.Player, 0);
            var unknownView = new SessionViewState(
                cur.Generation,
                TableConnectionState.Ready,
                binding,
                cur.PlayerSnapshot,
                cur.PublicSnapshot,
                cur.RoomSnapshot,
                new[] { unknownSnapshot },
                null);

            _presenter.OnSessionViewChanged(this, unknownView);
            Assert.IsTrue(_presenter.InteractionState.Pending!.NeedsReconciliation, "Reconciled Unknown receipt must set NeedsReconciliation");
            Assert.AreEqual(pendingReqId, _presenter.InteractionState.Pending.Intent.Command.RequestId.Value, "Pending request ID must be preserved");

            yield return null;
            var shutTask = _coordinator.ShutdownAsync("TEST_SHUTDOWN");
            while (!shutTask.IsCompleted) yield return null;

            Assert.IsFalse(_coordinator.CanSubmit, "CanSubmit must be false after shutdown");
            Assert.ThrowsAsync<InvalidOperationException>(async () =>
            {
                await _coordinator.SubmitAsync(TestCommand(), CancellationToken.None);
            });

            var specEnv = PlayModeScriptedTableChannel.CreatePublicSync("session_table_1", "room_table_1", 1, 68);
            var specView = new SessionViewState(
                2,
                TableConnectionState.Ready,
                PlayModeScriptedTableChannel.CreateBinding("session_table_1", "room_table_1", ProtocolRole.Spectator, -1),
                null,
                specEnv.SyncResponse.Public,
                null,
                null,
                null);

            _presenter.OnSessionViewChanged(this, specView);
            Assert.IsFalse(_presenter.LatestView!.Identity.IsPrivateAuthorized, "Must not be private authorized");
            Assert.IsNull(_presenter.LatestView.Own, "Own state must be null for spectator");

            _presenter.AnimationQueue.AcceptConfirmedBaseline(_presenter.LatestView);
            Assert.DoesNotThrow(() =>
            {
                _presenter.OnCancelSelectionClicked();
            });
        }

        private T FormalField<T>(string name) => (T)typeof(TablePresenter).GetField(name, BindingFlags.NonPublic | BindingFlags.Instance)!.GetValue(_presenter);

        private Button FormalButton(string name) => Array.Find(_presenter!.GetComponentsInChildren<Button>(true), b => b.name == name)!;

        private void FormalClick(Button b)
        {
            var e = new PointerEventData(EventSystem.current) { button = PointerEventData.InputButton.Left, pointerId = -1, position = new Vector2(640, 360) };
            ExecuteEvents.Execute(b.gameObject, e, ExecuteEvents.pointerDownHandler);
            ExecuteEvents.Execute(b.gameObject, e, ExecuteEvents.pointerUpHandler);
            ExecuteEvents.Execute(b.gameObject, e, ExecuteEvents.pointerClickHandler);
        }

        private static Vector2 ButtonScreenCenter(Canvas canvas, Button button)
        {
            var rect = button.GetComponent<RectTransform>();
            var camera = canvas.renderMode == RenderMode.ScreenSpaceOverlay ? null : canvas.worldCamera;
            Vector3 worldCenter = rect.TransformPoint(rect.rect.center);
            return RectTransformUtility.WorldToScreenPoint(camera, worldCenter);
        }

        private static bool RaycastHitsTarget(Vector2 screenPoint, GameObject target, out List<RaycastResult> results)
        {
            results = new List<RaycastResult>();
            var pointer = new PointerEventData(EventSystem.current) { position = screenPoint };
            EventSystem.current.RaycastAll(pointer, results);
            return results.Count > 0 &&
                   (results[0].gameObject == target || results[0].gameObject.transform.IsChildOf(target.transform));
        }

        private static void RaycastAndClickButton(Canvas canvas, Button button)
        {
            Vector2 center = ButtonScreenCenter(canvas, button);
            Assert.IsTrue(
                RaycastHitsTarget(center, button.gameObject, out var results),
                $"Expected raycast at {center} to hit {button.name}, top hit was {(results.Count > 0 ? results[0].gameObject.name : "<none>")}");
            var pointer = new PointerEventData(EventSystem.current)
            {
                button = PointerEventData.InputButton.Left,
                pointerId = -1,
                position = center
            };
            ExecuteEvents.Execute(button.gameObject, pointer, ExecuteEvents.pointerDownHandler);
            ExecuteEvents.Execute(button.gameObject, pointer, ExecuteEvents.pointerUpHandler);
            ExecuteEvents.Execute(button.gameObject, pointer, ExecuteEvents.pointerClickHandler);
        }

        private static void AssertButtonContainedInPanel(Canvas canvas, RectTransform panel, RectTransform button)
        {
            var camera = canvas.renderMode == RenderMode.ScreenSpaceOverlay ? null : canvas.worldCamera;
            var corners = new Vector3[4];
            button.GetWorldCorners(corners);
            for (int i = 0; i < corners.Length; i++)
            {
                Vector2 screenCorner = RectTransformUtility.WorldToScreenPoint(camera, corners[i]);
                Assert.IsTrue(
                    RectTransformUtility.RectangleContainsScreenPoint(panel, screenCorner, camera),
                    $"Corner {i} ({screenCorner}) of {button.name} extends outside {panel.name}.");
            }
        }

        [UnityTest]
        public IEnumerator R2FormalProbe01_RealAppliedReceipt_MustReleasePresenterPending()
        {
            yield return LoadAndBindTableSceneAsync();
            float deadline = Time.realtimeSinceStartup + 2.0f;
            while (Time.realtimeSinceStartup < deadline &&
                   (_presenter!.LatestView == null ||
                    _presenter.LatestView.Own == null ||
                    string.IsNullOrEmpty(_presenter.LatestView.Identity.ScopeId)))
            {
                _dispatcher?.Update();
                yield return null;
            }
            Assert.IsNotNull(_presenter!.LatestView?.Own, "Baseline snapshot must arrive before input.");
            Assert.IsFalse(string.IsNullOrEmpty(_presenter.LatestView!.Identity.ScopeId), "Baseline binding ScopeId must be bound.");
            _presenter.OnHandTileClicked(0); _presenter.OnDiscardButtonClicked();
            for (int i = 0; i < 25; i++) yield return null;
            Assert.AreEqual(1, GetUnresolvedOutboxCount());
            Envelope? sent = null;
            foreach (var env in _channel!.SentEnvelopes) if (env.MessageType == MessageType.Command) sent = env;
            Assert.IsNotNull(sent);
            var receipt = sent!.Clone(); receipt.Command = null; receipt.MessageType = MessageType.Receipt;
            receipt.Receipt = new Mahjong.Contracts.Wire.Receipt { Status = Mahjong.Contracts.Wire.ReceiptStatus.Applied, CommandVersion = 2, EventSeq = 102, EvaluatedStateVersion = 1 };
            var decoded = WireCodec.Decode(WireCodec.Encode(receipt));
            Assert.IsTrue(decoded.IsOk, "receipt decoding: " + decoded.Status + " / " + decoded.ErrorCode);
            _channel.EnqueueEnvelope(receipt);
            var pump = _session!.PumpOnceAsync(CancellationToken.None);
            while (!pump.IsCompleted) yield return null;
            for (int i = 0; i < 25; i++) { _dispatcher!.Update(); yield return null; }
            Assert.AreEqual(0, GetUnresolvedOutboxCount(), "probe requires Client accepted receipt; state=" + _session.State + " error=" + _session.LastError);
            Assert.IsNull(_presenter.InteractionState.Pending, "real Client ReceiptResolved must reach UI; dispatcher generation=" +
                _dispatcher.CurrentGeneration + " queued=" + _dispatcher.PendingCount + " dropped=" + _dispatcher.DroppedOldGenerationCount +
                " handlerErrors=" + _dispatcher.HandlerExceptionCount);
        }

        [UnityTest]
        public IEnumerator R2FormalProbe02_StaleFullBaseline_MustRespectModelRejection()
        {
            yield return LoadAndBindTableSceneAsync();
            _presenter!.OnSessionViewChanged(this, FormalProbeView(CreatePlayerBaselineEnvelope(stateVersion: 10).SyncResponse.Player));
            _presenter.OnSessionViewChanged(this, FormalProbeView(CreatePlayerBaselineEnvelope(stateVersion: 1).SyncResponse.Player, true));
            Assert.AreEqual(10UL, _presenter.LatestView!.Identity.StateVersion, "baseline does not authorize state rollback");
        }

        [UnityTest]
        public IEnumerator R2FormalProbe03_OlderGeneration_MustNotReplaceNewIdentity()
        {
            yield return LoadAndBindTableSceneAsync();
            var snap = CreatePlayerBaselineEnvelope(stateVersion: 2).SyncResponse.Player;
            _presenter!.OnSessionViewChanged(this, new SessionViewState(2, TableConnectionState.Ready, _session!.Binding, snap, null, null, null, null, true));
            _presenter.OnSessionViewChanged(this, FormalProbeView(snap, true));
            Assert.AreEqual(2, _presenter.LatestView!.Identity.Generation);
        }

        [UnityTest]
        public IEnumerator R2FormalProbe04_AuthorizationLost_MustCancelVisiblePrivateAnimation()
        {
            yield return LoadAndBindTableSceneAsync();
            var snap = CreatePlayerBaselineEnvelope(stateVersion: 2).SyncResponse.Player; snap.Cursor.ProjectionSeq = 2; snap.PrivateView.DrawnTileId = 128;
            _presenter!.OnSessionViewChanged(this, FormalProbeView(snap));
            typeof(TablePresenter).GetMethod("UpdateAnimationBanner", BindingFlags.NonPublic | BindingFlags.Instance)!.Invoke(_presenter, null);
            var banner = FormalField<TextMeshProUGUI>("_animationBannerText");
            Assert.IsTrue(banner.gameObject.activeSelf);
            _presenter.OnSessionViewChanged(this, FormalProbeView(snap, false, TableConnectionState.Closed));
            Assert.IsFalse(banner.gameObject.activeInHierarchy, "private confirmed tile still visible after authorization loss");
        }

        [UnityTest]
        public IEnumerator R2FormalProbe05_ClearAll_MustScrubInactivePrivateText()
        {
            yield return LoadAndBindTableSceneAsync();
            var texts = FormalField<TextMeshProUGUI[]>("_handTileTexts"); Assert.IsNotEmpty(texts[0].text);
            _presenter!.ClearAll();
            Assert.IsEmpty(texts[0].text, "inactive hand objects must not retain private text");
        }

        [UnityTest]
        public IEnumerator R2FormalProbe06_PausedCandidatePointer_MustNotSubmit()
        {
            yield return LoadAndBindTableSceneAsync();
            var snap = CreatePlayerBaselineEnvelope(stateVersion: 2).SyncResponse.Player;
            snap.PrivateView.Decision.Actions.Clear();
            snap.PrivateView.Decision.Actions.Add(new LegalActionView { ActionType = 5, OptionId = "chi_A", TileIds = { 0, 4 } });
            snap.PrivateView.Decision.Actions.Add(new LegalActionView { ActionType = 5, OptionId = "chi_B", TileIds = { 4, 8 } });
            _presenter!.OnSessionViewChanged(this, FormalProbeView(snap)); _presenter.OnActionButtonClicked(PlayerActionKind.DeclareChi);
            UiInputLifecycle.Instance.OnPause();
            FormalClick(FormalButton("CandidateOption_1"));
            for (int i = 0; i < 25; i++) yield return null;
            UiInputLifecycle.Instance.OnResume();
            Assert.AreEqual(0, GetUnresolvedOutboxCount(), "candidate selection must obey pause gate");
        }

        [UnityTest]
        public IEnumerator R2FormalProbe07_SevenBeamCandidates_MustAllBeReachable()
        {
            yield return LoadAndBindTableSceneAsync();
            var snap = CreatePlayerBaselineEnvelope(stateVersion: 2).SyncResponse.Player;
            snap.PrivateView.Cheat.BeamSwap = new BeamSwapView { OfferId = "beam_seven", HasDeadline = true, DeadlineRemainingMs = 10000 };
            snap.PrivateView.Cheat.BeamSwap.SelectableHandTileIds.Add(0);
            for (uint i = 0; i < 7; i++) snap.PrivateView.Cheat.BeamSwap.Candidates.Add(new BeamSwapCandidateView { Slot = i, SlotKind = BeamSwapSlotKind.Wall, SlotIndex = i, TileId = 36 + i });
            _presenter!.OnSessionViewChanged(this, FormalProbeView(snap)); _presenter.OpenBeamSwapDialog();
            int reachable = 0; foreach (var b in _presenter.GetComponentsInChildren<Button>()) if (b.name.StartsWith("BeamSlot_")) reachable++;
            Assert.GreaterOrEqual(reachable, 7, "all server candidates must be reachable or paginated");
        }

        [UnityTest]
        public IEnumerator R2FormalProbe08_PauseResume_MustInvalidateOldDiscardSelection()
        {
            yield return LoadAndBindTableSceneAsync();
            _presenter!.OnHandTileClicked(0); Assert.IsTrue(_presenter.InteractionState.Selection.HasSelection);
            _presenter.SendMessage("OnApplicationPause", true, SendMessageOptions.DontRequireReceiver);
            UiInputLifecycle.Instance.OnPause(); yield return null;
            _presenter.SendMessage("OnApplicationPause", false, SendMessageOptions.DontRequireReceiver);
            UiInputLifecycle.Instance.OnResume();
            Assert.IsFalse(_presenter.InteractionState.Selection.HasSelection, "old selection must expire across pause/resume");
        }

        [UnityTest]
        public IEnumerator R2FormalProbe09_BeamOfferChanged_MustRequireExplicitReselection()
        {
            yield return LoadAndBindTableSceneAsync();
            var snap = CreatePlayerBaselineEnvelope(stateVersion: 2).SyncResponse.Player;
            snap.PrivateView.Cheat.BeamSwap = new BeamSwapView { OfferId = "beam_old", HasDeadline = true, DeadlineRemainingMs = 10000 };
            snap.PrivateView.Cheat.BeamSwap.SelectableHandTileIds.Add(0);
            snap.PrivateView.Cheat.BeamSwap.Candidates.Add(new BeamSwapCandidateView { Slot = 0, SlotKind = BeamSwapSlotKind.Wall, SlotIndex = 0, TileId = 36 });
            _presenter!.OnSessionViewChanged(this, FormalProbeView(snap)); _presenter.OpenBeamSwapDialog();
            _presenter.OnHandTileClicked(0); _presenter.OnBeamSlotClicked(0);
            snap.StateVersion = 3; snap.Cursor.ProjectionSeq = 3; snap.PrivateView.Cheat.BeamSwap.OfferId = "beam_new";
            _presenter.OnSessionViewChanged(this, FormalProbeView(snap));
            var confirm = FormalButton("ConfirmBeamSwapButton"); if (confirm.gameObject.activeInHierarchy) FormalClick(confirm);
            for (int i = 0; i < 25; i++) yield return null;
            Assert.AreEqual(0, GetUnresolvedOutboxCount(), "old beam choice must not target new offer");
        }

        [UnityTest]
        public IEnumerator R2FormalProbe10_AvailableCheatActivation_MustHaveReachableButtons()
        {
            yield return LoadAndBindTableSceneAsync();
            var factory = new TableCommandIntentFactory(new SystemTableClientClock());
            var view = _presenter!.LatestView!;
            var owner = new TableCommandOwnerContext(new RequestId("activation_probe"), new RequestScopeId(view.Identity.ScopeId), new StateVersion(view.Identity.StateVersion), new OwnerEpoch(view.Identity.OwnerEpoch));
            Assert.DoesNotThrow(() => factory.CreateSubmitSleeveBloom(view, owner));
            Assert.DoesNotThrow(() => factory.CreateSubmitBeamSwap(view, owner));
            bool sleeve = FormalButton("SleeveBloomButton").gameObject.activeInHierarchy;
            bool beam = FormalButton("BeamSwapButton").gameObject.activeInHierarchy;
            Assert.IsTrue(sleeve && beam, "factory-supported activations must be reachable before offers; sleeve=" + sleeve + " beam=" + beam);
        }

        [UnityTest]
        public IEnumerator R3FormalProbe01_AuthorizationLossMustScrubInactivePrivateText()
        {
            yield return LoadAndBindTableSceneAsync();
            var texts = FormalField<TextMeshProUGUI[]>("_handTileTexts");
            Assert.IsNotEmpty(texts[0].text);
            var snap = CreatePlayerBaselineEnvelope(stateVersion: 2).SyncResponse.Player;
            _presenter!.OnSessionViewChanged(this, FormalProbeView(snap, false, TableConnectionState.Closed));
            Assert.IsNull(_presenter.LatestView!.Own);
            Assert.IsFalse(texts[0].gameObject.activeInHierarchy);
            Assert.IsEmpty(texts[0].text, "revoked private tile retained in inactive object");
        }

        [UnityTest]
        public IEnumerator R3FormalProbe02_UnbindMustClearVisiblePrivateState()
        {
            yield return LoadAndBindTableSceneAsync();
            var panel = FormalField<GameObject>("_ownHandPanelRoot");
            Assert.IsTrue(panel.activeInHierarchy);
            _presenter!.Unbind();
            Assert.IsTrue(!panel.activeInHierarchy || string.IsNullOrEmpty(FormalField<TextMeshProUGUI[]>("_handTileTexts")[0].text), "Unbind left old private hand visible");
        }

        [UnityTest]
        public IEnumerator R3FormalProbe03_NinthBeamCandidateMustHaveDistinctClickablePosition()
        {
            yield return LoadAndBindTableSceneAsync();
            var snap = CreatePlayerBaselineEnvelope(stateVersion: 2).SyncResponse.Player;
            snap.PrivateView.Cheat.BeamSwap = new BeamSwapView { OfferId = "beam_nine", HasDeadline = true, DeadlineRemainingMs = 10000 };
            snap.PrivateView.Cheat.BeamSwap.SelectableHandTileIds.Add(0);
            for (uint i = 0; i < 9; i++) snap.PrivateView.Cheat.BeamSwap.Candidates.Add(new BeamSwapCandidateView { Slot = i, SlotKind = BeamSwapSlotKind.Wall, SlotIndex = i, TileId = 36 + i });
            _presenter!.OnSessionViewChanged(this, FormalProbeView(snap));
            _presenter.OpenBeamSwapDialog();
            Canvas.ForceUpdateCanvases();
            var first = (RectTransform)FormalButton("BeamSlot_0").transform;
            var last = (RectTransform)FormalButton("BeamSlot_8").transform;
            CaptureScreen("r3_nine_beam_candidates.png");
            Assert.Greater(Vector3.Distance(first.position, last.position), 1f, "slot 8 overlays slot 0: first=" + first.position + " last=" + last.position);
        }

        [UnityTest]
        public IEnumerator R3FormalProbe04_SeventhActionCandidateMustHaveDistinctClickablePosition()
        {
            yield return LoadAndBindTableSceneAsync();
            var snap = CreatePlayerBaselineEnvelope(stateVersion: 2).SyncResponse.Player;
            snap.PrivateView.Decision.Actions.Clear();
            for (int i = 0; i < 7; i++) snap.PrivateView.Decision.Actions.Add(new LegalActionView { ActionType = 5, OptionId = "chi_" + i, TileIds = { 0, 4 } });
            _presenter!.OnSessionViewChanged(this, FormalProbeView(snap));
            _presenter.OnActionButtonClicked(PlayerActionKind.DeclareChi);
            Canvas.ForceUpdateCanvases();
            var first = (RectTransform)FormalButton("CandidateOption_0").transform;
            var last = (RectTransform)FormalButton("CandidateOption_6").transform;
            CaptureScreen("r3_seven_action_candidates.png");
            Assert.Greater(Vector3.Distance(first.position, last.position), 1f, "option 6 overlays option 0: first=" + first.position + " last=" + last.position);
        }

        [UnityTest]
        public IEnumerator R3FormalProbe05_ControlEpochChangeMustInvalidateLocalTileMarkSelection()
        {
            yield return LoadAndBindTableSceneAsync();
            _presenter!.OpenTileMarkDialog();
            for (int i = 0; i < 3; i++) _presenter.OnHandTileClicked(i);
            Assert.AreEqual(3, FormalField<List<uint>>("_tileMarkSelectedTiles").Count);
            var snap = CreatePlayerBaselineEnvelope(stateVersion: 2).SyncResponse.Player;
            snap.Cursor.ProjectionSeq = 2;
            snap.PrivateView.Decision.ControlEpoch = 2;
            _presenter.OnSessionViewChanged(this, FormalProbeView(snap));
            var confirm = FormalButton("ConfirmTileMarkButton");
            if (confirm.gameObject.activeInHierarchy) FormalClick(confirm);
            for (int i = 0; i < 30; i++) yield return null;
            Assert.AreEqual(0, GetUnresolvedOutboxCount(), "old local tile-mark selection silently retargeted new control epoch");
        }

        [UnityTest]
        public IEnumerator R3FormalProbe06_AnimationFenceRejectionMustNotCommitDisplay()
        {
            yield return LoadAndBindTableSceneAsync();
            Assert.AreEqual(101UL, _presenter!.LatestView!.Identity.EventSeq);
            var snap = CreatePlayerBaselineEnvelope(stateVersion: 2, eventSeq: 100).SyncResponse.Player;
            snap.Cursor.ProjectionSeq = 2;
            snap.PrivateView.DrawnTileId = 128;
            _presenter.OnSessionViewChanged(this, FormalProbeView(snap));
            Assert.AreEqual(101UL, _presenter.LatestView!.Identity.EventSeq, "animation queue rejected EventSeqRegression but presenter committed regressed snapshot: rejection=" + _presenter.AnimationQueue.LastRejection);
        }

        [UnityTest]
        public IEnumerator R3FormalProbe07_OffTurnWindowMustUseOffTurnActivationCommand()
        {
            yield return LoadAndBindTableSceneAsync();
            var snap = CreatePlayerBaselineEnvelope(stateVersion: 2).SyncResponse.Player;
            snap.Cursor.ProjectionSeq = 2;
            snap.PublicView.Board.CurrentSeat = 1;
            snap.PrivateView.Cheat.WindowId = "window_offturn_confirmed";
            _presenter!.OnSessionViewChanged(this, FormalProbeView(snap));
            var view = _presenter.LatestView!;
            var owner = new TableCommandOwnerContext(new RequestId("offturn_probe"), new RequestScopeId(view.Identity.ScopeId), new StateVersion(view.Identity.StateVersion), new OwnerEpoch(view.Identity.OwnerEpoch));
            Assert.DoesNotThrow(() => new TableCommandIntentFactory(new SystemTableClientClock()).CreateSubmitSleeveBloomOffTurn(view, owner));
            FormalClick(FormalButton("SleeveBloomButton"));
            for (int i = 0; i < 30; i++) yield return null;
            Assert.AreEqual(1, GetUnresolvedOutboxCount());
            Assert.AreEqual(CommandKind.SubmitSleeveBloomOffTurn, _presenter.InteractionState.Pending!.Intent.Kind, "confirmed off-turn window sent immediate activation instead");
        }

        [UnityTest]
        public IEnumerator R4FormalProbe01_RejectedRoundBaselineMustNotPoisonAnimationContext()
        {
            yield return LoadAndBindTableSceneAsync();
            var rejected = CreatePlayerBaselineEnvelope().SyncResponse.Player;
            rejected.RoundId = "round_invalid_same_version";
            _presenter!.OnSessionViewChanged(this, FormalProbeView(rejected, true));
            Assert.AreEqual("round_1", _presenter.LatestView!.Identity.RoundId);
            var valid = CreatePlayerBaselineEnvelope(stateVersion: 2).SyncResponse.Player;
            valid.Cursor.ProjectionSeq = 2;
            _presenter.OnSessionViewChanged(this, FormalProbeView(valid));
            Assert.AreEqual(2UL, _presenter.LatestView!.Identity.StateVersion, "valid update frozen after model rejection; queue=" + _presenter.AnimationQueue.LastRejection);
        }

        [UnityTest]
        public IEnumerator R4FormalProbe02_AuthorizationRestoreWithoutBaselineMustResume()
        {
            yield return LoadAndBindTableSceneAsync();
            var revoked = CreatePlayerBaselineEnvelope(stateVersion: 2).SyncResponse.Player;
            revoked.Cursor.ProjectionSeq = 2;
            _presenter!.OnSessionViewChanged(this, FormalProbeView(revoked, false, TableConnectionState.Closed));
            Assert.IsNull(_presenter.LatestView!.Own);
            var restored = CreatePlayerBaselineEnvelope(stateVersion: 3).SyncResponse.Player;
            restored.Cursor.ProjectionSeq = 3;
            _presenter.OnSessionViewChanged(this, FormalProbeView(restored));
            Assert.IsNotNull(_presenter.LatestView!.Own, "authorized snapshot rejected after loss; queue=" + _presenter.AnimationQueue.LastRejection);
            Assert.AreEqual(3UL, _presenter.LatestView.Identity.StateVersion);
            restored.StateVersion = 4;
            restored.Cursor.ProjectionSeq = 4;
            _presenter.OnSessionViewChanged(this, FormalProbeView(restored));
            Assert.AreEqual(4UL, _presenter.LatestView.Identity.StateVersion);
        }

        [UnityTest]
        public IEnumerator R4FormalProbe03_AuthorizationRestoreWithBaselineMustResume()
        {
            yield return LoadAndBindTableSceneAsync();
            var revoked = CreatePlayerBaselineEnvelope(stateVersion: 2).SyncResponse.Player;
            revoked.Cursor.ProjectionSeq = 2;
            _presenter!.OnSessionViewChanged(this, FormalProbeView(revoked, false, TableConnectionState.Closed));
            var restored = CreatePlayerBaselineEnvelope(stateVersion: 3).SyncResponse.Player;
            restored.Cursor.ProjectionSeq = 3;
            _presenter.OnSessionViewChanged(this, FormalProbeView(restored, true));
            Assert.IsNotNull(_presenter.LatestView!.Own);
            restored.StateVersion = 4;
            restored.Cursor.ProjectionSeq = 4;
            _presenter.OnSessionViewChanged(this, FormalProbeView(restored));
            Assert.AreEqual(4UL, _presenter.LatestView!.Identity.StateVersion);
        }

        [UnityTest]
        public IEnumerator R4FormalProbe04_UnchangedNoDecisionOfferMustKeepDialogOpenAndSubmittable()
        {
            yield return LoadAndBindTableSceneAsync(false);
            var snap = CreatePlayerBaselineEnvelope(stateVersion: 2, hasDecision: false).SyncResponse.Player;
            snap.Cursor.ProjectionSeq = 2;
            snap.PrivateView.Cheat.SleeveBloom = new SleeveBloomView
            {
                OfferId = "stable_offer",
                Mode = "IMMEDIATE",
                DrawKind = SleeveBloomDrawKind.Normal,
                FirstTileId = 0,
                SecondTileId = 4,
                HasDeadline = true,
                DeadlineRemainingMs = 10000
            };
            _presenter!.OnSessionViewChanged(this, FormalProbeView(snap));
            _presenter.OpenSleeveBloomDialog();
            var dialog = FormalField<GameObject>("_sleeveBloomDialog");
            Assert.IsTrue(dialog.activeInHierarchy, "offer must open");

            // 1. Duplicate snapshot: dialog remains open
            _presenter.OnSessionViewChanged(this, FormalProbeView(snap));
            Assert.IsTrue(dialog.activeInHierarchy, "unchanged confirmed offer was closed by duplicate snapshot");

            // 2. Cursor update: dialog remains open
            snap.Cursor.ProjectionSeq = 3;
            _presenter.OnSessionViewChanged(this, FormalProbeView(snap));
            Assert.IsTrue(dialog.activeInHierarchy, "unchanged confirmed offer was closed by stream cursor advance");

            // 3. Public state update in same round: dialog remains open
            snap.Cursor.ProjectionSeq = 4;
            snap.PublicView.Board.WallRemaining = 60;
            _presenter.OnSessionViewChanged(this, FormalProbeView(snap));
            Assert.IsTrue(dialog.activeInHierarchy, "unchanged confirmed offer was closed by public board update");

            // 4. Verify actual click submits to canonical outbox
            FormalClick(FormalButton("SleeveStoreButton"));
            for (int i = 0; i < 30; i++) yield return null;
            Assert.AreEqual(1, GetUnresolvedOutboxCount(), "clicking choice button must emit to outbox even without normal decision");
            Assert.AreEqual(CommandKind.SubmitSleeveBloomChoice, _presenter.InteractionState.Pending!.Intent.Kind);

            // 5. Negative matrix: offer changed closes dialog
            snap.StateVersion = 3;
            snap.Cursor.ProjectionSeq = 5;
            snap.PrivateView.Cheat.SleeveBloom.OfferId = "new_offer";
            _presenter.OnSessionViewChanged(this, FormalProbeView(snap));
            Assert.IsFalse(dialog.activeInHierarchy, "dialog must close when offer id changes");

            // 6. Reopen with new offer, then verify authorization loss closes dialog
            _presenter.OpenSleeveBloomDialog();
            Assert.IsTrue(dialog.activeInHierarchy);
            _presenter.OnSessionViewChanged(this, FormalProbeView(snap, false, TableConnectionState.Closed));
            Assert.IsFalse(dialog.activeInHierarchy, "dialog must close when authorization is lost");
        }

        [UnityTest]
        public IEnumerator LiteSleevePreselectionCanBeCancelledBeforeAnOrdinaryDraw() => LiteConfirmDraw(cancel: true);

        [UnityTest]
        public IEnumerator LiteTileMarkRemainsVisibleBetweenTurnsAndSubmitsFourSelectedTiles() =>
            LiteCheatAfterAutomaticDraw(CommandKind.SubmitTileMark);

        [UnityTest]
        public IEnumerator LiteSleeveBloomCanActivateAfterAnAutomaticDraw() =>
            LiteCheatAfterAutomaticDraw(CommandKind.SubmitSleeveBloom);

        [UnityTest]
        public IEnumerator LiteBeamSwapCanActivateAfterAnAutomaticDraw() =>
            LiteCheatAfterAutomaticDraw(CommandKind.SubmitBeamSwap);

        private IEnumerator LiteCheatAfterAutomaticDraw(CommandKind expected)
        {
            static void UseOpeningBoard(PlayerSnapshot snapshot)
            {
                if (snapshot.PrivateView.Cheat?.TileMark != null) snapshot.PrivateView.Cheat.TileMark.RequiredTiles = 4;
                var board = snapshot.PublicView.Board;
                board.Phase = GamePhase.CheatWindow;
                board.LastDiscard = null;
                board.DoraIndicators.RemoveAt(1);
                foreach (PlayerPublicView seat in board.Players)
                {
                    seat.Discards.Clear();
                    seat.Melds.Clear();
                    seat.ConcealedMelds.Clear();
                    seat.Riichi = false;
                }
            }

            yield return LoadAndBindTableSceneAsync(false, UseOpeningBoard);
            LocalLiteRunContext.Initialize(
                Path.Combine(Path.GetTempPath(), "mahjong-lite-cheats-" + Guid.NewGuid().ToString("N")), "test", "test", "test");
            try
            {
                var mark = FormalButton("TileMarkButton"); // Required size comes from the seat.
                var sleeve = FormalButton("SleeveBloomButton");
                var beam = FormalButton("BeamSwapButton");
                var buttons = new[] { mark, sleeve, beam };
                var dealt = CreatePlayerPushEnvelope().PlayerUpdate.Snapshot;
                UseOpeningBoard(dealt);
                _presenter!.OnSessionViewChanged(this, FormalProbeView(dealt));
                Assert.IsTrue(mark.interactable, "mark remains usable after the initial deal");
                Assert.IsFalse(sleeve.interactable, "the dealer extra tile cannot activate Sleeve Bloom");
                Assert.IsFalse(beam.interactable, "the dealer extra tile cannot activate Beam Swap");

                var waiting = CreatePlayerPushEnvelope(stateVersion: 3, eventSeq: 103, projectionSeq: 3,
                    hasDecision: false).PlayerUpdate.Snapshot;
                UseOpeningBoard(waiting);
                waiting.PublicView.Board.CurrentSeat = 1;
                waiting.PrivateView.ClearDrawnTileId();
                waiting.PublicView.Board.Players[0].Discards.Add(new DiscardView { TileId = 26, TurnNumber = 1 });
                _presenter.OnSessionViewChanged(this, FormalProbeView(waiting));
                foreach (Button button in buttons)
                {
                    Assert.IsTrue(button.gameObject.activeInHierarchy, button.name);
                    Assert.IsFalse(button.interactable, button.name);
                }
                StringAssert.Contains("100", FormalField<TextMeshProUGUI>("_cheatPointsText").text);

                var drawn = CreatePlayerPushEnvelope(stateVersion: 4, eventSeq: 104, projectionSeq: 4).PlayerUpdate.Snapshot;
                UseOpeningBoard(drawn);
                drawn.PublicView.Board.WallRemaining--;
                drawn.PublicView.Board.Players[0].Discards.Add(new DiscardView { TileId = 26, TurnNumber = 1 });
                drawn.PrivateView.DrawnTileId = 28;
                _presenter.OnSessionViewChanged(this, FormalProbeView(drawn));
                yield return null;
                Canvas.ForceUpdateCanvases();
                foreach (Button button in buttons) Assert.IsTrue(button.interactable, button.name);

                if (expected == CommandKind.SubmitTileMark)
                {
                    RaycastAndClickButton(_canvas!, mark);
                    Assert.IsTrue(FormalField<GameObject>("_tileMarkDialog").activeInHierarchy);
                    for (int tile = 0; tile < 4; tile++) _presenter.OnHandTileClicked(tile);
                    FormalClick(FormalButton("ConfirmTileMarkButton"));
                }
                else
                {
                    RaycastAndClickButton(_canvas!, expected == CommandKind.SubmitSleeveBloom ? sleeve : beam);
                }
                for (int frame = 0; frame < 30 && GetUnresolvedOutboxCount() == 0; frame++) yield return null;
                Assert.AreEqual(1, GetUnresolvedOutboxCount());
                Assert.AreEqual(expected, _presenter.InteractionState.Pending!.Intent.Kind);
            }
            finally
            {
                LocalLiteRunContext.ResetForTest();
            }
        }

        [UnityTest]
        public IEnumerator LiteArmedKanDrawSubmitsSleeveBloomOnlyOnDrawConfirmation() => LiteConfirmDraw(cancel: false);

        [UnityTest]
        public IEnumerator LiteRiichiPreselectionWaitsForTheOwnersDraw() => LiteConfirmDraw(cancel: false, preselectOffTurn: true);

        private IEnumerator LiteConfirmDraw(bool cancel, bool preselectOffTurn = false)
        {
            yield return LoadAndBindTableSceneAsync(false);
            LocalLiteRunContext.Initialize(
                Path.Combine(Path.GetTempPath(), "mahjong-confirm-draw-" + Guid.NewGuid().ToString("N")), "test", "test", "test");
            try
            {
                Button sleeve = FormalButton("SleeveBloomButton");
                if (preselectOffTurn)
                {
                    var foreignDiscard = CreatePlayerBaselineEnvelope(stateVersion: 2, hasDecision: false).SyncResponse.Player;
                    foreignDiscard.Cursor.ProjectionSeq = 2;
                    foreignDiscard.PublicView.Board.CurrentSeat = 1;
                    foreignDiscard.PublicView.Board.Players[0].Riichi = true;
                    foreignDiscard.PrivateView.ClearDrawnTileId();
                    _presenter!.OnSessionViewChanged(this, FormalProbeView(foreignDiscard));
                    yield return null;
                    Canvas.ForceUpdateCanvases();
                    RaycastAndClickButton(_canvas!, sleeve);
                    Assert.AreEqual(0, GetUnresolvedOutboxCount());

                    var awaitingDecision = foreignDiscard.Clone();
                    awaitingDecision.StateVersion = 3;
                    awaitingDecision.Cursor.ProjectionSeq = 3;
                    awaitingDecision.PublicView.Board.CurrentSeat = 0;
                    awaitingDecision.PublicView.Board.Phase = GamePhase.Draw;
                    _presenter.OnSessionViewChanged(this, FormalProbeView(awaitingDecision));
                }

                ulong version = preselectOffTurn ? 4UL : 2UL;
                var snapshot = CreatePlayerBaselineEnvelope(stateVersion: version).SyncResponse.Player;
                snapshot.Cursor.ProjectionSeq = version;
                snapshot.PublicView.Board.Phase = cancel || preselectOffTurn ? GamePhase.Draw : GamePhase.KanDraw;
                snapshot.PublicView.Board.Players[0].Riichi = preselectOffTurn;
                snapshot.PrivateView.ClearDrawnTileId();
                snapshot.PrivateView.Decision.Actions.Clear();
                snapshot.PrivateView.Decision.Actions.Add(new LegalActionView
                {
                    ActionType = (uint)ProtocolActionType.DrawTile,
                    OptionId = "draw"
                });
                _presenter!.OnSessionViewChanged(this, FormalProbeView(snapshot));
                yield return null;
                Canvas.ForceUpdateCanvases();

                Button draw = FormalButton("DiscardButton");
                Assert.IsTrue(sleeve.gameObject.activeInHierarchy);
                Assert.IsTrue(draw.gameObject.activeInHierarchy);
                if (!preselectOffTurn)
                {
                    RaycastAndClickButton(_canvas!, sleeve);
                    yield return null;
                }
                if (cancel)
                {
                    RaycastAndClickButton(_canvas!, sleeve);
                    yield return null;
                }
                Assert.AreEqual(0, GetUnresolvedOutboxCount(), "Preselection and cancellation must not submit a paid command.");
                RaycastAndClickButton(_canvas!, draw);
                for (int i = 0; i < 30; i++) yield return null;

                Assert.AreEqual(1, GetUnresolvedOutboxCount());
                Assert.AreEqual(cancel ? CommandKind.SubmitAction : CommandKind.SubmitSleeveBloom,
                    _presenter.InteractionState.Pending!.Intent.Kind);
            }
            finally
            {
                LocalLiteRunContext.ResetForTest();
            }
        }

        [UnityTest]
        public IEnumerator OctopusThirdSleeveCandidate_IsShownAndClickedThroughClientOutbox()
        {
            yield return LoadAndBindTableSceneAsync(false);
            var snap = CreatePlayerBaselineEnvelope(stateVersion: 2, hasDecision: false).SyncResponse.Player;
            snap.Cursor.ProjectionSeq = 2;
            snap.PrivateView.Cheat.SleeveBloom = new SleeveBloomView
            {
                OfferId = "octopus-third-offer",
                Mode = "IMMEDIATE",
                DrawKind = SleeveBloomDrawKind.Normal,
                FirstTileId = 0,
                SecondTileId = 4,
                ThirdTileId = 8
            };
            _presenter!.OnSessionViewChanged(this, FormalProbeView(snap));
            _presenter.OpenSleeveBloomDialog();
            yield return null;
            Canvas.ForceUpdateCanvases();

            var dialog = FormalField<GameObject>("_sleeveBloomDialog");
            Button third = FormalButton("SleeveBloomCandidate3");
            Assert.IsTrue(dialog.activeInHierarchy);
            Assert.IsTrue(third.gameObject.activeInHierarchy, "third choice should only appear for a confirmed third candidate");
            AssertButtonContainedInPanel(_canvas!, dialog.GetComponent<RectTransform>(), third.GetComponent<RectTransform>());
            RaycastAndClickButton(_canvas!, third);
            for (int i = 0; i < 30; i++) yield return null;

            Assert.AreEqual(1, GetUnresolvedOutboxCount(), "third choice must submit through the canonical Client outbox");
            TableCommandIntent intent = _presenter.InteractionState.Pending!.Intent;
            Assert.AreEqual(CommandKind.SubmitSleeveBloomChoice, intent.Kind);
            Assert.AreEqual(
                CommandPayloadFactory.SubmitSleeveBloomChoice("octopus-third-offer", SleeveBloomChoice.Third).Digest,
                intent.Command.Payload.Digest);
        }

        [UnityTest]
        public IEnumerator SleeveBloomThirdCandidate_IsHiddenAndRejectedWhenProjectionOmitsIt()
        {
            yield return LoadAndBindTableSceneAsync(false);
            var snap = CreatePlayerBaselineEnvelope(stateVersion: 2, hasDecision: false).SyncResponse.Player;
            snap.Cursor.ProjectionSeq = 2;
            snap.PrivateView.Cheat.SleeveBloom = new SleeveBloomView
            {
                OfferId = "two-candidate-offer",
                Mode = "IMMEDIATE",
                DrawKind = SleeveBloomDrawKind.Normal,
                FirstTileId = 0,
                SecondTileId = 4
            };
            _presenter!.OnSessionViewChanged(this, FormalProbeView(snap));
            _presenter.OpenSleeveBloomDialog();
            yield return null;
            Canvas.ForceUpdateCanvases();

            Button third = FormalButton("SleeveBloomCandidate3");
            Assert.IsFalse(third.gameObject.activeInHierarchy, "third choice must remain hidden when the confirmed offer has two candidates");
            Vector2 hiddenCenter = ButtonScreenCenter(_canvas!, third);
            Assert.IsFalse(
                RaycastHitsTarget(hiddenCenter, third.gameObject, out _),
                "hidden third candidate button must not intercept pointer raycasts");
            _presenter.OnSleeveChoiceClicked(SleeveBloomChoice.Third);
            for (int i = 0; i < 20; i++) yield return null;
            Assert.AreEqual(0, GetUnresolvedOutboxCount(), "unavailable third choice must not reach the Client outbox");
        }

        private sealed class RecordingLiteMenuNavigation : IAppNavigation, ILocalLiteNavigation
        {
            public string? StartedScenarioId { get; private set; }
            public string? StartedCharacterId { get; private set; }
            public bool IsLocalGameStartAvailable => true;
            public void OpenLobby() { }
            public void BackToMenu() { }
            public void RequestQuit() { }
            public Task<LocalGameStartResult> StartLocalGameAsync() => StartLocalGameAsync(null);
            public Task<LocalGameStartResult> StartLocalGameAsync(string? scenarioId) =>
                StartLocalGameAsync(scenarioId, "player");
            public Task<LocalGameStartResult> StartLocalGameAsync(string? scenarioId, string characterId)
            {
                StartedScenarioId = scenarioId;
                StartedCharacterId = characterId;
                return Task.FromResult(LocalGameStartResult.Started());
            }
            public Task<LocalGameStartResult> RestartLocalGameAsync() => Task.FromResult(LocalGameStartResult.Started());
            public Task<bool> ReturnToMenuLiteAsync() => Task.FromResult(true);
        }

        [UnityTest]
        public IEnumerator LiteAutoSort_SelectsDisplayedPhysicalTileAndCanBeTurnedOff()
        {
            LocalLiteRunContext.ResetForTest();
            LocalLiteRunContext.Initialize(
                Path.Combine(Path.GetTempPath(), "mahjong-hand-sort-" + Guid.NewGuid().ToString("N")),
                "test", "test", "sort-playmode");
            try
            {
                yield return LoadAndBindTableSceneAsync();
                var snap = CreatePlayerBaselineEnvelope(stateVersion: 2).SyncResponse.Player;
                snap.Cursor.ProjectionSeq = 2;
                var tiles = snap.PrivateView.ClosedTiles;
                for (int i = 0; i < tiles.Count / 2; i++)
                {
                    uint first = tiles[i];
                    tiles[i] = tiles[tiles.Count - 1 - i];
                    tiles[tiles.Count - 1 - i] = first;
                }
                snap.PrivateView.Decision.Actions.Clear();
                snap.PrivateView.Decision.Actions.Add(new LegalActionView
                {
                    ActionType = 4, OptionId = "discard_zero", TileIds = { 0 }
                });
                snap.PrivateView.Decision.Actions.Add(new LegalActionView
                {
                    ActionType = 4, OptionId = "discard_twenty_four", TileIds = { 24 }
                });
                _presenter!.OnSessionViewChanged(this, FormalProbeView(snap));
                Assert.AreEqual(24u, _presenter.LatestView!.Own!.ClosedTiles[0],
                    "authority order must remain untouched");

                // Recreate the button as if the table bound a projection before Start,
                // when no tile is selected and the cancel button is disabled.
                Button cancel = FormalButton("CancelSelectionButton");
                Assert.IsFalse(cancel.interactable);
                UnityEngine.Object.DestroyImmediate(FormalButton("LocalLiteHandSortButton").gameObject);
                typeof(TablePresenter).GetMethod("EnsureHandSortButton", BindingFlags.Instance | BindingFlags.NonPublic)!
                    .Invoke(_presenter, null);
                Button sort = FormalButton("LocalLiteHandSortButton");
                Assert.IsTrue(sort.gameObject.activeInHierarchy && sort.IsInteractable(),
                    "The sort button must accept input independently of its disabled template.");
                // Let newly created graphics and layout register with the raycaster.
                yield return null;
                Canvas.ForceUpdateCanvases();
                Assert.IsTrue(_presenter.IsV3TableActive, "LocalLite must activate V3 table by default.");
                Button firstLegacyTile = FormalField<Button[]>("_handTileButtons")[0];
                Assert.IsFalse(firstLegacyTile.gameObject.activeInHierarchy,
                    "Legacy hand tile buttons must remain hidden when V3 own hand is active.");
                Button firstTile = _presenter.V3TableView!.GetOwnSlotButton(0)!;
                Assert.IsNotNull(firstTile, "V3 own hand slot 0 must exist.");
                Assert.IsTrue(firstTile.gameObject.activeInHierarchy, "V3 own hand slot 0 must be active.");
                RaycastAndClickButton(_canvas!, firstTile);
                Assert.AreEqual(0u, _presenter.InteractionState.Selection.Action!.TileIds[0],
                    "sorted visual index must select the matching entity");

                RaycastAndClickButton(_canvas!, sort);
                RaycastAndClickButton(_canvas!, firstTile);
                Assert.AreEqual(24u, _presenter.InteractionState.Selection.Action!.TileIds[0],
                    "sort-off visual index must select the original first entity");

                RaycastAndClickButton(_canvas!, sort);
                RaycastAndClickButton(_canvas!, firstTile);
                Assert.AreEqual(0u, _presenter.InteractionState.Selection.Action!.TileIds[0]);
                Assert.AreEqual(0, GetUnresolvedOutboxCount(), "sorting is presentation-only");
            }
            finally
            {
                LocalLiteRunContext.ResetForTest();
            }
        }

        [UnityTest]
        public IEnumerator V3OwnHand_DuplicatesRedFivePostMeldDisabledCheatsAndPrivacy()
        {
            LocalLiteRunContext.ResetForTest();
            LocalLiteRunContext.Initialize(
                Path.Combine(Path.GetTempPath(), "mahjong-v3-matrix-" + Guid.NewGuid().ToString("N")),
                "test", "test", "v3-matrix-playmode");
            try
            {
                yield return LoadAndBindTableSceneAsync(configureBaseline: snap1 =>
                {
                    snap1.PrivateView.ClosedTiles.Clear();
                    snap1.PrivateView.ClosedTiles.AddRange(new uint[] { 19, 1, 16, 0, 8, 12, 36, 40, 44, 72, 76, 80, 108 });
                    snap1.PrivateView.DrawnTileId = 55;
                    snap1.PrivateView.Decision.Actions.Clear();
                    foreach (uint id in new uint[] { 0, 1, 16, 19, 55 })
                    {
                        snap1.PrivateView.Decision.Actions.Add(new LegalActionView
                        {
                            ActionType = 4, OptionId = "discard_" + id, TileIds = { id }
                        });
                    }
                });
                var v3 = _presenter!.V3TableView!;
                Assert.IsNotNull(v3);
                Assert.IsTrue(_presenter.IsV3TableActive);
                yield return null;
                Canvas.ForceUpdateCanvases();

                // Sorted order: [0, 1, 8, 12, 16, 19, 36, 40, 44, 72, 76, 80, 108], Drawn=55 (slot 13)
                Assert.AreEqual(14, v3.ActiveOwnSlotCount);
                // Slot 1 is duplicate entity 1u (not 0u)
                RaycastAndClickButton(_canvas!, v3.GetOwnSlotButton(1)!);
                Assert.AreEqual(1u, _presenter.InteractionState.Selection.Action!.TileIds[0]);
                Assert.AreEqual(1, v3.CurrentState!.Selected);

                // Slot 4 is normal 5m (16u), Slot 5 is red 5m (19u)
                RaycastAndClickButton(_canvas!, v3.GetOwnSlotButton(5)!);
                Assert.AreEqual(19u, _presenter.InteractionState.Selection.Action!.TileIds[0]);
                Assert.AreEqual(5, v3.CurrentState!.Selected);
                RaycastAndClickButton(_canvas!, v3.GetOwnSlotButton(4)!);
                Assert.AreEqual(16u, _presenter.InteractionState.Selection.Action!.TileIds[0]);
                Assert.AreEqual(4, v3.CurrentState!.Selected);

                // Double-click Drawn slot 13 (55u, tsumogiri) -> commits once; repeated click while pending must NOT resubmit
                int motionBeforePending = v3.MotionStartedCount;
                Button drawnSlot = v3.GetOwnSlotButton(13)!;
                RaycastAndClickButton(_canvas!, drawnSlot);
                Assert.AreEqual(55u, _presenter.InteractionState.Selection.Action!.TileIds[0]);
                Assert.AreEqual(13, v3.CurrentState!.Selected);
                RaycastAndClickButton(_canvas!, drawnSlot);
                for (int f = 0; f < 30 && GetUnresolvedOutboxCount() == 0; f++) yield return null;
                Assert.AreEqual(1, GetUnresolvedOutboxCount(), "Double-click on V3 drawn slot must submit once.");
                Assert.AreEqual(CommandKind.SubmitAction, _presenter.InteractionState.Pending!.Intent.Kind);
                Assert.AreEqual(-1, v3.CurrentState!.Selected, "Pending submit must clear lifted selection immediately.");
                Assert.IsTrue(v3.CurrentState.DrawnDisabled, "Pending submit must disable V3 drawn slot immediately.");
                Assert.AreEqual(motionBeforePending, v3.MotionStartedCount, "An unconfirmed command must not start motion.");
                Assert.AreEqual(0, v3.ActiveMotionCount);
                Canvas.ForceUpdateCanvases();
                Assert.AreEqual(0, v3.Graphic!.LastHiddenRiverSlotCount);
                Assert.IsFalse(drawnSlot.interactable, "Pending submit must disable Button.interactable immediately.");
                for (int d = 0; d < 13; d++)
                {
                    Assert.IsTrue(v3.CurrentState.HandDisabled[d], $"Slot {d} must be disabled while command is pending.");
                    Assert.IsFalse(v3.GetOwnSlotButton(d)!.interactable, $"Slot {d} button must be non-interactable while pending.");
                }
                Envelope? sent1 = null;
                foreach (var env in _channel!.SentEnvelopes) if (env.MessageType == MessageType.Command) sent1 = env;
                Assert.IsNotNull(sent1);
                var payload1 = Mahjong.Contracts.CanonicalPayloadParser.Parse(sent1!.Command.CanonicalPayload.Span);
                CollectionAssert.AreEqual(new uint[] { 55u }, payload1.RequireRepeatedUInt32(Mahjong.Contracts.CommandPayloadFields.TileIds, "tileIds"));

                RaycastAndClickButton(_canvas!, v3.GetOwnSlotButton(0)!);
                Assert.AreEqual(1, GetUnresolvedOutboxCount(), "Click while pending must not submit a second command.");

                // Rejected receipt must restore playable state & re-enable legal discard buttons without awaiting next push.
                var reject1 = sent1.Clone();
                reject1.Command = null;
                reject1.MessageType = MessageType.Receipt;
                reject1.Receipt = new Mahjong.Contracts.Wire.Receipt
                {
                    Status = Mahjong.Contracts.Wire.ReceiptStatus.Rejected,
                    ReasonCode = "TEST_REJECTED",
                    CommandVersion = 2,
                    EventSeq = 102,
                    EvaluatedStateVersion = 1
                };
                Assert.IsTrue(WireCodec.Decode(WireCodec.Encode(reject1)).IsOk);
                _channel.EnqueueEnvelope(reject1);
                var pumpRej = _session!.PumpOnceAsync(CancellationToken.None);
                while (!pumpRej.IsCompleted) yield return null;
                for (int i = 0; i < 25; i++) { _dispatcher!.Update(); yield return null; }
                Assert.AreEqual(0, GetUnresolvedOutboxCount(), "Rejected receipt must release outbox.");
                Assert.IsNull(_presenter.InteractionState.Pending, "Rejected receipt must clear Pending.");
                Assert.AreEqual(motionBeforePending, v3.MotionStartedCount, "A rejected command must not start motion.");
                Assert.AreEqual(0, v3.ActiveMotionCount);
                Canvas.ForceUpdateCanvases();
                Assert.AreEqual(0, v3.Graphic!.LastHiddenRiverSlotCount);
                Assert.IsFalse(v3.CurrentState.HandDisabled[0], "Legal slot 0 must re-enable after Rejected receipt.");
                Assert.IsTrue(v3.GetOwnSlotButton(0)!.interactable, "Legal slot 0 Button.interactable must recover after rejection.");

                // Resubmit and resolve with Applied receipt before continuing to post-meld hand.
                RaycastAndClickButton(_canvas!, drawnSlot);
                RaycastAndClickButton(_canvas!, drawnSlot);
                for (int f = 0; f < 30 && GetUnresolvedOutboxCount() == 0; f++) yield return null;
                Assert.AreEqual(1, GetUnresolvedOutboxCount());
                Envelope? sentApplied = null;
                foreach (var env in _channel.SentEnvelopes) if (env.MessageType == MessageType.Command) sentApplied = env;
                Assert.IsNotNull(sentApplied);

                var receipt1 = sentApplied!.Clone();
                receipt1.Command = null;
                receipt1.MessageType = MessageType.Receipt;
                receipt1.Receipt = new Mahjong.Contracts.Wire.Receipt
                {
                    Status = Mahjong.Contracts.Wire.ReceiptStatus.Applied,
                    CommandVersion = 2,
                    EventSeq = 102,
                    EvaluatedStateVersion = 1
                };
                Assert.IsTrue(WireCodec.Decode(WireCodec.Encode(receipt1)).IsOk);
                _channel.EnqueueEnvelope(receipt1);
                var pump1 = _session.PumpOnceAsync(CancellationToken.None);
                while (!pump1.IsCompleted) yield return null;
                for (int i = 0; i < 25; i++) { _dispatcher!.Update(); yield return null; }
                Assert.AreEqual(0, GetUnresolvedOutboxCount(), "Receipt should release outbox pending entry.");
                Assert.IsNull(_presenter.InteractionState.Pending, "Receipt should release Presenter Pending state.");

                // 2. Post-meld hand: 10 closed tiles, NO drawn tile, 1 Pon meld, slot 0 (0u) disabled (Kuikae)
                var snap2 = CreatePlayerPushEnvelope(stateVersion: 3, eventSeq: 103, projectionSeq: 3).PlayerUpdate.Snapshot;
                snap2.PublicView.Board.Players[0].HandCount = 10;
                var ponMeld = new MeldView { Type = MeldType.Pon, FromSeat = 1, CalledTileId = 108 };
                ponMeld.TileIds.AddRange(new uint[] { 109, 110, 108 });
                snap2.PublicView.Board.Players[0].Melds.Add(ponMeld);
                snap2.PrivateView.OwnerMelds.Add(ponMeld);
                snap2.PrivateView.ClosedTiles.Clear();
                snap2.PrivateView.ClosedTiles.AddRange(new uint[] { 0, 1, 8, 12, 16, 36, 40, 44, 72, 76 });
                snap2.PrivateView.ClearDrawnTileId();
                snap2.PrivateView.Decision.DecisionId = "dec_meld_3";
                snap2.PrivateView.Decision.DeadlineRemainingMs = 200; // Short deadline to verify clock expiration transition without next snapshot
                snap2.PrivateView.Decision.Actions.Clear();
                snap2.PrivateView.Decision.Actions.Add(new LegalActionView { ActionType = 4, OptionId = "discard_1", TileIds = { 1 } });
                _presenter.OnSessionViewChanged(this, FormalProbeView(snap2));
                yield return null;
                Canvas.ForceUpdateCanvases();

                Assert.AreEqual(10, v3.ActiveOwnSlotCount, "Post-meld without drawn tile must expose exactly 10 V3 slots.");
                Assert.IsTrue(v3.CurrentState!.HandDisabled[0], "Kuikae non-discardable slot 0 must be marked disabled.");
                Assert.IsFalse(v3.GetOwnSlotButton(0)!.interactable, "Disabled Kuikae button must be non-interactable.");
                Assert.IsFalse(v3.CurrentState.HandDisabled[1], "Discardable slot 1 must be enabled.");
                Assert.IsTrue(v3.GetOwnSlotButton(1)!.interactable, "Discardable slot 1 button must be interactable.");

                int outboxBefore = GetUnresolvedOutboxCount();
                RaycastAndClickButton(_canvas!, v3.GetOwnSlotButton(0)!);
                Assert.IsFalse(_presenter.InteractionState.Selection.HasSelection, "Disabled slot click must not select.");
                Assert.AreEqual(outboxBefore, GetUnresolvedOutboxCount());

                RaycastAndClickButton(_canvas!, v3.GetOwnSlotButton(1)!);
                Assert.AreEqual(1u, _presenter.InteractionState.Selection.Action!.TileIds[0]);
                Assert.AreEqual(1, v3.CurrentState.Selected);

                // Let the 200ms decision clock expire without pushing a new snapshot -> must drop selection & disable all slots.
                yield return new WaitForSecondsRealtime(0.28f);
                yield return null;
                Canvas.ForceUpdateCanvases();
                Assert.IsFalse(_presenter.InteractionState.Selection.HasSelection, "Expired decision must drop selection.");
                Assert.AreEqual(-1, v3.CurrentState.Selected, "Expired decision must lower lifted tile visually.");
                Assert.IsTrue(v3.CurrentState.HandDisabled[1], "Expired decision must disable previously playable tile.");
                Assert.IsFalse(v3.GetOwnSlotButton(1)!.interactable, "Expired decision must set Button.interactable=false.");
                int sentAfterExpiryBefore = _channel.SentEnvelopes.Count;
                RaycastAndClickButton(_canvas!, v3.GetOwnSlotButton(1)!);
                Assert.AreEqual(sentAfterExpiryBefore, _channel.SentEnvelopes.Count, "Clicking after expiry must send 0 commands.");

                // 3. Round switch: Empty TileMark candidates -> all disabled; Subset candidates -> disabled tile blocked from 4-pick quota
                var snapEmptyMark = CreatePlayerPushEnvelope(stateVersion: 4, eventSeq: 104, projectionSeq: 4).PlayerUpdate.Snapshot;
                snapEmptyMark.RoundId = "round_2";
                snapEmptyMark.PrivateView.Decision.DecisionId = "dec_cheat_empty";
                snapEmptyMark.PrivateView.Cheat.TileMark.SelectableTileIds.Clear();
                _presenter.OnSessionViewChanged(this, FormalProbeView(snapEmptyMark));
                yield return null;
                Canvas.ForceUpdateCanvases();
                Assert.IsFalse(FormalButton("TileMarkButton").interactable,
                    "Empty TileMark selectable list must disable TileMarkButton.");
                RaycastAndClickButton(_canvas!, FormalButton("TileMarkButton"));
                Assert.IsFalse(FormalField<GameObject>("_tileMarkDialog").activeInHierarchy,
                    "Disabled TileMarkButton must not open dialog via UI raycast.");

                // Open TileMark with partial subset candidates {0,4,8,12,16} (tile 1u at slot 1 is excluded).
                var snapSubset = CreatePlayerPushEnvelope(stateVersion: 5, eventSeq: 105, projectionSeq: 5).PlayerUpdate.Snapshot;
                snapSubset.RoundId = "round_2";
                snapSubset.PrivateView.Decision.DecisionId = "dec_cheat_4a";
                snapSubset.PrivateView.ClosedTiles.Clear();
                snapSubset.PrivateView.ClosedTiles.AddRange(new uint[] { 0, 1, 4, 8, 12, 16, 20, 24, 28, 32, 36, 40, 44 });
                snapSubset.PrivateView.Cheat.TileMark.SelectableTileIds.Clear();
                snapSubset.PrivateView.Cheat.TileMark.SelectableTileIds.AddRange(new uint[] { 0, 4, 8, 12, 16 });
                _presenter.OnSessionViewChanged(this, FormalProbeView(snapSubset));
                yield return null;
                Canvas.ForceUpdateCanvases();

                RaycastAndClickButton(_canvas!, FormalButton("TileMarkButton"));
                yield return null;
                Canvas.ForceUpdateCanvases();
                Assert.IsTrue(FormalField<GameObject>("_tileMarkDialog").activeInHierarchy);
                Assert.IsTrue(v3.CurrentState.HandDisabled[1], "Tile 1u not in TileMark candidates must be disabled.");
                Assert.IsFalse(v3.GetOwnSlotButton(1)!.interactable);
                RaycastAndClickButton(_canvas!, v3.GetOwnSlotButton(1)!);
                Assert.AreEqual(0, FormalField<List<uint>>("_tileMarkSelectedTiles").Count, "Disabled TileMark slot must not consume pick quota.");

                // Mid-dialog snapshot update with empty candidates closes LocalLite TileMark dialog and disables TileMarkButton.
                var snapMidEmpty = CreatePlayerPushEnvelope(stateVersion: 6, eventSeq: 106, projectionSeq: 6).PlayerUpdate.Snapshot;
                snapMidEmpty.RoundId = "round_2";
                snapMidEmpty.PrivateView.Decision.DecisionId = "dec_cheat_4b";
                snapMidEmpty.PrivateView.ClosedTiles.Clear();
                snapMidEmpty.PrivateView.ClosedTiles.AddRange(new uint[] { 0, 1, 4, 8, 12, 16, 20, 24, 28, 32, 36, 40, 44 });
                snapMidEmpty.PrivateView.Cheat.TileMark.SelectableTileIds.Clear();
                _presenter.OnSessionViewChanged(this, FormalProbeView(snapMidEmpty));
                yield return null;
                Canvas.ForceUpdateCanvases();
                Assert.IsFalse(FormalField<GameObject>("_tileMarkDialog").activeInHierarchy,
                    "Mid-dialog empty candidates in LocalLite must auto-close TileMark dialog.");
                Assert.IsFalse(FormalButton("TileMarkButton").interactable,
                    "Mid-dialog empty candidates must disable TileMarkButton.");
                Assert.AreEqual(0, FormalField<List<uint>>("_tileMarkSelectedTiles").Count);

                // Even if the dialog panel is open under empty candidates (e.g. non-LocalLite path), SyncV3TableState must lock all slots.
                FormalField<GameObject>("_tileMarkDialog").SetActive(true);
                typeof(TablePresenter).GetMethod("RenderOwnHand", BindingFlags.Instance | BindingFlags.NonPublic)!
                    .Invoke(_presenter, new object[] { _presenter.LatestView! });
                yield return null;
                Canvas.ForceUpdateCanvases();
                for (int k = 0; k < 13; k++)
                {
                    Assert.IsTrue(v3.CurrentState.HandDisabled[k], "Empty TileMark selectable list must disable every slot.");
                    Assert.IsFalse(v3.GetOwnSlotButton(k)!.interactable);
                    RaycastAndClickButton(_canvas!, v3.GetOwnSlotButton(k)!);
                }
                Assert.AreEqual(0, FormalField<List<uint>>("_tileMarkSelectedTiles").Count, "Clicking disabled slots under empty TileMark list must consume 0 quota.");
                RaycastAndClickButton(_canvas!, FormalButton("CancelTileMarkButton"));

                // Restore subset candidates and complete valid 4-tile TileMark submission
                var snap3 = CreatePlayerPushEnvelope(stateVersion: 7, eventSeq: 107, projectionSeq: 7).PlayerUpdate.Snapshot;
                snap3.RoundId = "round_2";
                snap3.PrivateView.Decision.DecisionId = "dec_cheat_4";
                snap3.PrivateView.ClosedTiles.Clear();
                snap3.PrivateView.ClosedTiles.AddRange(new uint[] { 0, 1, 4, 8, 12, 16, 20, 24, 28, 32, 36, 40, 44 });
                snap3.PrivateView.Cheat.TileMark.SelectableTileIds.Clear();
                snap3.PrivateView.Cheat.TileMark.SelectableTileIds.AddRange(new uint[] { 0, 4, 8, 12, 16 });
                _presenter.OnSessionViewChanged(this, FormalProbeView(snap3));
                yield return null;
                Canvas.ForceUpdateCanvases();

                RaycastAndClickButton(_canvas!, FormalButton("TileMarkButton"));
                yield return null;
                Canvas.ForceUpdateCanvases();
                Assert.IsTrue(FormalField<GameObject>("_tileMarkDialog").activeInHierarchy);
                Assert.IsTrue(v3.CurrentState.HandDisabled[1], "Tile 1u not in TileMark candidates must be disabled.");
                Assert.IsFalse(v3.GetOwnSlotButton(1)!.interactable);
                RaycastAndClickButton(_canvas!, v3.GetOwnSlotButton(1)!);
                Assert.AreEqual(0, FormalField<List<uint>>("_tileMarkSelectedTiles").Count, "Disabled TileMark slot must not consume pick quota.");

                foreach (int slotIdx in new[] { 0, 2, 3, 4 })
                {
                    RaycastAndClickButton(_canvas!, v3.GetOwnSlotButton(slotIdx)!);
                    Assert.IsTrue(v3.GetOwnSlotButton(slotIdx)!.transform.Find("V3OwnTileMarkBadge")!.gameObject.activeSelf);
                }
                int sentBeforeMark = _channel.SentEnvelopes.Count;
                RaycastAndClickButton(_canvas!, FormalButton("ConfirmTileMarkButton"));
                for (int f = 0; f < 30 && (_channel.SentEnvelopes.Count == sentBeforeMark || GetUnresolvedOutboxCount() == 0); f++) yield return null;
                if (_channel.SentEnvelopes.Count <= sentBeforeMark)
                {
                    string statusBanner = FormalField<TextMeshProUGUI>("_statusBannerText")?.text ?? "<null>";
                    Assert.Fail($"Expected SubmitTileMark envelope. Sent={_channel.SentEnvelopes.Count}, Before={sentBeforeMark}, Outbox={GetUnresolvedOutboxCount()}, Pending={_presenter.InteractionState.Pending?.Intent.Kind}, DialogActive={FormalField<GameObject>("_tileMarkDialog").activeSelf}, SelectedCount={FormalField<List<uint>>("_tileMarkSelectedTiles").Count}, Status={statusBanner}");
                }
                Assert.AreEqual(CommandKind.SubmitTileMark, _presenter.InteractionState.Pending!.Intent.Kind);

                // Release TileMark pending before press-then-snapshot-change test
                Envelope? sentMark = null;
                foreach (var env in _channel.SentEnvelopes)
                    if (env.MessageType == MessageType.Command && env.Command.Type == Mahjong.Contracts.Wire.CommandType.SubmitTileMark) sentMark = env;
                Assert.IsNotNull(sentMark);
                var markReceipt = sentMark!.Clone();
                markReceipt.Command = null;
                markReceipt.MessageType = MessageType.Receipt;
                markReceipt.Receipt = new Mahjong.Contracts.Wire.Receipt
                {
                    Status = Mahjong.Contracts.Wire.ReceiptStatus.Applied,
                    CommandVersion = 2,
                    EventSeq = 105,
                    EvaluatedStateVersion = 1
                };
                Assert.IsTrue(WireCodec.Decode(WireCodec.Encode(markReceipt)).IsOk);
                _channel.EnqueueEnvelope(markReceipt);
                var pumpMark = _session.PumpOnceAsync(CancellationToken.None);
                while (!pumpMark.IsCompleted) yield return null;
                for (int i = 0; i < 25; i++) { _dispatcher!.Update(); yield return null; }
                Assert.IsNull(_presenter.InteractionState.Pending);

                // 3b. PointerDown on slot 0 -> snapshot swaps slot 0 entity + decision + controlEpoch -> PointerUp/Click must NOT migrate gesture to new entity
                var snapBeforePress = CreatePlayerPushEnvelope(stateVersion: 8, eventSeq: 108, projectionSeq: 8).PlayerUpdate.Snapshot;
                snapBeforePress.RoundId = "round_2";
                snapBeforePress.PrivateView.Decision.DecisionId = "dec_press_8";
                snapBeforePress.PrivateView.Decision.ControlEpoch = 1;
                snapBeforePress.PrivateView.Control.ControlEpoch = 1;
                snapBeforePress.PrivateView.ClosedTiles.Clear();
                snapBeforePress.PrivateView.ClosedTiles.AddRange(new uint[] { 0, 4, 8, 12, 16, 20, 24, 28, 32, 36, 40, 44, 48 });
                snapBeforePress.PrivateView.Decision.Actions.Clear();
                snapBeforePress.PrivateView.Decision.Actions.Add(new LegalActionView { ActionType = 4, OptionId = "discard_0", TileIds = { 0 } });
                snapBeforePress.PrivateView.Decision.Actions.Add(new LegalActionView { ActionType = 4, OptionId = "discard_4", TileIds = { 4 } });
                _presenter.OnSessionViewChanged(this, FormalProbeView(snapBeforePress));
                yield return null;
                Canvas.ForceUpdateCanvases();

                Button slot0 = v3.GetOwnSlotButton(0)!;
                Vector2 slot0Pt = ButtonScreenCenter(_canvas!, slot0);
                var pedDown = new PointerEventData(EventSystem.current)
                {
                    button = PointerEventData.InputButton.Left,
                    pointerId = -1,
                    position = slot0Pt
                };
                ExecuteEvents.Execute(slot0.gameObject, pedDown, ExecuteEvents.pointerDownHandler);

                var snapAfterSwap = CreatePlayerPushEnvelope(stateVersion: 9, eventSeq: 109, projectionSeq: 9).PlayerUpdate.Snapshot;
                snapAfterSwap.RoundId = "round_2";
                snapAfterSwap.PrivateView.Decision.DecisionId = "dec_press_9";
                snapAfterSwap.PrivateView.Decision.ControlEpoch = 2;
                snapAfterSwap.PrivateView.Control.ControlEpoch = 2;
                snapAfterSwap.PrivateView.ClosedTiles.Clear();
                snapAfterSwap.PrivateView.ClosedTiles.AddRange(new uint[] { 4, 8, 12, 16, 20, 24, 28, 32, 36, 40, 44, 48, 52 });
                snapAfterSwap.PrivateView.Decision.Actions.Clear();
                snapAfterSwap.PrivateView.Decision.Actions.Add(new LegalActionView { ActionType = 4, OptionId = "discard_4", TileIds = { 4 } });
                _presenter.OnSessionViewChanged(this, FormalProbeView(snapAfterSwap));
                yield return null;
                Canvas.ForceUpdateCanvases();

                int sentBeforeStaleRelease = _channel.SentEnvelopes.Count;
                ExecuteEvents.Execute(slot0.gameObject, pedDown, ExecuteEvents.pointerUpHandler);
                ExecuteEvents.Execute(slot0.gameObject, pedDown, ExecuteEvents.pointerClickHandler);
                Assert.IsFalse(_presenter.InteractionState.Selection.HasSelection, "Released pointer across swapped entity/epoch must NOT select new entity.");
                Assert.AreEqual(sentBeforeStaleRelease, _channel.SentEnvelopes.Count, "Released pointer across swapped snapshot must NOT submit.");

                // 4. Privacy loss / Spectator immediately scrubs V3 own hand slots
                _presenter.OnSessionViewChanged(this, FormalProbeView(snapAfterSwap, false, TableConnectionState.Connecting));
                yield return null;
                Assert.AreEqual(0, v3.ActiveOwnSlotCount, "Losing private authorization must scrub all V3 own hand slots.");
            }
            finally
            {
                LocalLiteRunContext.ResetForTest();
            }
        }

        [UnityTest]
        public IEnumerator V3OwnHand_ReconcilerRejectsMismatchedScopeRequestRejectWrongEntityAndAcceptsClaimedDiscard()
        {
            LocalLiteRunContext.ResetForTest();
            LocalLiteRunContext.Initialize(
                Path.Combine(Path.GetTempPath(), "mahjong-v3-rec-" + Guid.NewGuid().ToString("N")),
                "test", "test", "v3-reconciler-matrix");
            try
            {
                yield return LoadAndBindTableSceneAsync(configureBaseline: snap1 =>
                {
                    snap1.PrivateView.ClosedTiles.Clear();
                    snap1.PrivateView.ClosedTiles.AddRange(new uint[] { 0, 4, 8, 12, 16, 19, 20, 24, 28, 32, 36, 40, 44 });
                    snap1.PrivateView.DrawnTileId = 55;
                    snap1.PrivateView.Decision.Actions.Clear();
                    snap1.PrivateView.Decision.Actions.Add(new LegalActionView { ActionType = 4, OptionId = "discard_55", TileIds = { 55 } });
                    snap1.PrivateView.Decision.Actions.Add(new LegalActionView { ActionType = 4, OptionId = "discard_19", TileIds = { 19 } });
                });
                yield return null;
                Canvas.ForceUpdateCanvases();

                var reconciler = new V3RoundActionReconciler();
                var mapper = new PlayerTableProjectionMapper(new SystemTableClientClock());
                void OnCoordReceipt(object? sender, TableReceiptResolvedEventArgs e) => reconciler.RecordReceipt(e);
                void OnCoordChanged(object? sender, SessionViewState s)
                {
                    reconciler.RecordPublication(s, s.PlayerSnapshot != null ? mapper.Project(s) : null);
                }

                _coordinator!.ReceiptResolved += OnCoordReceipt;
                _coordinator.Changed += OnCoordChanged;
                try
                {
                    // 1. No command submitted -> advancing to RoundEnd/new DecisionId MUST fail TryBeginAttempt (0 credit).
                    Assert.IsFalse(
                        reconciler.TryBeginAttempt(_presenter!, _presenter!.LatestView, PlayerActionKind.DiscardTile, 55u, true, out _, out string noCmdFail),
                        "No pending command must fail attempt binding.");
                    StringAssert.StartsWith("PENDING_INTENT_MISSING", noCmdFail);

                    // 2. Real double-click submits discard A (drawn 55u, tsumogiri=true).
                    int cmdCountBeforeA = 0;
                    foreach (var env in _channel!.SentEnvelopes) if (env.MessageType == MessageType.Command) cmdCountBeforeA++;
                    Mahjong.Unity.UI.Prototype.V3TableView v3 = _presenter.V3TableView!;
                    Button drawnSlot = v3.GetOwnSlotButton(13)!;
                    PlayerTableViewState preView = _presenter.LatestView!;
                    RaycastAndClickButton(_canvas!, drawnSlot);
                    RaycastAndClickButton(_canvas!, drawnSlot);
                    for (int f = 0; f < 60; f++)
                    {
                        int c = 0;
                        foreach (var env in _channel.SentEnvelopes) if (env.MessageType == MessageType.Command) c++;
                        if (GetUnresolvedOutboxCount() > 0 && c > cmdCountBeforeA) break;
                        yield return null;
                    }

                    Assert.IsTrue(
                        reconciler.TryBeginAttempt(_presenter, preView, PlayerActionKind.DiscardTile, 55u, true, out V3PendingActionAttempt? attemptA, out string beginFailA),
                        beginFailA);
                    Envelope sentA = null!;
                    foreach (var env in _channel.SentEnvelopes) if (env.MessageType == MessageType.Command) sentA = env;
                    Assert.IsNotNull(sentA);

                    // 2a. Wrong RequestId (B != A) Applied receipt must NOT credit A.
                    var wrongReqArgs = new TableReceiptResolvedEventArgs(
                        new PendingCommandSnapshot(
                            new Mahjong.Contracts.IdempotencyKey("test", new RequestScopeId(attemptA!.ExpectedScopeId), new Mahjong.Contracts.RequestId("req_other_B")),
                            CommandKind.SubmitAction, "abc", 16, true, false, false, null, null, false),
                        new OutboxResolution(
                            OutboxDisposition.Applied, Mahjong.Contracts.ReceiptStatus.Applied, string.Empty,
                            new Mahjong.Contracts.StateVersion(2), new Mahjong.Contracts.StateVersion(2), new Mahjong.Contracts.EventSeq(102), null, "abc", false));
                    reconciler.RecordReceipt(wrongReqArgs);
                    Assert.IsFalse(reconciler.TryReconcile(attemptA, _presenter.LatestView, out _, out string? wrongReqTermFail));
                    Assert.IsNull(wrongReqTermFail, "Unmatched receipt B must leave A pending, not resolve it.");

                    // 2b. Wrong ScopeId Applied receipt with A's RequestId must NOT credit A.
                    var wrongScopeArgs = new TableReceiptResolvedEventArgs(
                        new PendingCommandSnapshot(
                            new Mahjong.Contracts.IdempotencyKey("test", new RequestScopeId("scope_wrong"), new Mahjong.Contracts.RequestId(attemptA.ExpectedRequestId)),
                            CommandKind.SubmitAction, "abc", 16, true, false, false, null, null, false),
                        new OutboxResolution(
                            OutboxDisposition.Applied, Mahjong.Contracts.ReceiptStatus.Applied, string.Empty,
                            new Mahjong.Contracts.StateVersion(2), new Mahjong.Contracts.StateVersion(2), new Mahjong.Contracts.EventSeq(102), null, "abc", false));
                    reconciler.RecordReceipt(wrongScopeArgs);
                    Assert.IsFalse(reconciler.TryReconcile(attemptA, _presenter.LatestView, out _, out string? wrongScopeTermFail));
                    Assert.IsNull(wrongScopeTermFail);

                    // 2c. A returns Rejected while late B Applied arrives -> must terminally fail A (0 credit).
                    var rejectA = sentA.Clone();
                    rejectA.Command = null;
                    rejectA.MessageType = MessageType.Receipt;
                    rejectA.Receipt = new Mahjong.Contracts.Wire.Receipt
                    {
                        Status = Mahjong.Contracts.Wire.ReceiptStatus.Rejected,
                        ReasonCode = "TEST_REJECT_A",
                        CommandVersion = 2,
                        EventSeq = 102,
                        EvaluatedStateVersion = 1
                    };
                    _channel.EnqueueEnvelope(rejectA);
                    yield return PumpAndDispatch();
                    reconciler.RecordReceipt(wrongReqArgs); // late B Applied
                    Assert.IsFalse(reconciler.TryReconcile(attemptA, _presenter.LatestView, out _, out string? rejFail));
                    StringAssert.StartsWith("RECEIPT_REJECTED", rejFail);

                    // 3. A2 Applied, but TileDiscarded event / river reports WRONG tile entity (44 != 55) -> fails DISCARD_EVENT_MISMATCH.
                    reconciler.Clear();
                    int cmdCountBeforeA2 = 0;
                    foreach (var env in _channel.SentEnvelopes) if (env.MessageType == MessageType.Command) cmdCountBeforeA2++;
                    RaycastAndClickButton(_canvas!, drawnSlot);
                    RaycastAndClickButton(_canvas!, drawnSlot);
                    for (int f = 0; f < 60; f++)
                    {
                        int c = 0;
                        foreach (var env in _channel.SentEnvelopes) if (env.MessageType == MessageType.Command) c++;
                        if (GetUnresolvedOutboxCount() > 0 && c > cmdCountBeforeA2) break;
                        yield return null;
                    }
                    Assert.IsTrue(reconciler.TryBeginAttempt(_presenter, _presenter.LatestView, PlayerActionKind.DiscardTile, 55u, true, out V3PendingActionAttempt? attemptA2, out _));
                    Envelope sentA2 = null!;
                    foreach (var env in _channel.SentEnvelopes) if (env.MessageType == MessageType.Command) sentA2 = env;
                    var appliedA2 = sentA2.Clone();
                    appliedA2.Command = null;
                    appliedA2.MessageType = MessageType.Receipt;
                    appliedA2.Receipt = new Mahjong.Contracts.Wire.Receipt
                    {
                        Status = Mahjong.Contracts.Wire.ReceiptStatus.Applied,
                        CommandVersion = 2,
                        EventSeq = 102,
                        EvaluatedStateVersion = 1
                    };
                    _channel.EnqueueEnvelope(appliedA2);
                    yield return PumpAndDispatch();
                    var wrongEntitySnap = CreatePlayerPushEnvelope(stateVersion: 2, eventSeq: 102, projectionSeq: 2).PlayerUpdate.Snapshot;
                    wrongEntitySnap.PublicView.Board.Players[0].Discards.Add(new DiscardView { TileId = 44, TurnNumber = 1, Tsumogiri = true });
                    wrongEntitySnap.PrivateView.Decision.DecisionId = "dec_next_after_wrong_tile";
                    _channel.EnqueueEnvelope(B2bTypedPush(
                        wrongEntitySnap, 1, 2, false,
                        B2bEvent(102, 0, WireEventType.TileDiscarded, EventVisibility.Public, 2,
                            e => e.TileDiscarded = new TileDiscarded { TurnNumber = 1, Player = 0, TileId = 44, Tsumogiri = false })));
                    yield return PumpAndDispatch();
                    Assert.IsFalse(reconciler.TryReconcile(attemptA2!, _presenter.LatestView, out _, out string? mismatchFail));
                    StringAssert.StartsWith("DISCARD_EVENT_MISMATCH", mismatchFail);

                    // 4. Positive Claimed Discard: A3 (tedashi tile 19u, tsumogiri=false) Applied + TileDiscarded + PonDeclared removes 19u from river -> PASSES.
                    reconciler.Clear();
                    var nextSnap = CreatePlayerPushEnvelope(stateVersion: 3, eventSeq: 103, projectionSeq: 3).PlayerUpdate.Snapshot;
                    nextSnap.PublicView.Board.Players[0].Discards.Add(new DiscardView { TileId = 44, TurnNumber = 1, Tsumogiri = true });
                    nextSnap.PrivateView.Decision.DecisionId = "dec_claimed_3";
                    nextSnap.PrivateView.ClosedTiles.Clear();
                    nextSnap.PrivateView.ClosedTiles.AddRange(new uint[] { 0, 4, 8, 12, 16, 19, 20, 24, 28, 32, 36, 40, 44 });
                    nextSnap.PrivateView.DrawnTileId = 55;
                    nextSnap.PrivateView.Decision.Actions.Clear();
                    nextSnap.PrivateView.Decision.Actions.Add(new LegalActionView { ActionType = 4, OptionId = "discard_19", TileIds = { 19 } });
                    _channel.EnqueueEnvelope(B2bTypedPush(
                        nextSnap, 2, 3, false,
                        B2bEvent(103, 0, WireEventType.TileDrawn, EventVisibility.Private, 3,
                            e => e.TileDrawn = new TileDrawn { TurnNumber = 2, Player = 0, TileId = 55, WallRemaining = 68 })));
                    yield return PumpAndDispatch();
                    Assert.AreEqual("dec_claimed_3", _presenter.LatestView?.Own?.Decision?.DecisionId,
                        $"nextSnap not applied: state={_session!.State} err={_session.LastError}");

                    Button slot5 = v3.GetOwnSlotButton(5)!; // 19u
                    PlayerTableViewState preClaimView = _presenter.LatestView!;
                    int cmdCountBeforeA3 = 0;
                    foreach (var env in _channel.SentEnvelopes) if (env.MessageType == MessageType.Command) cmdCountBeforeA3++;
                    RaycastAndClickButton(_canvas!, slot5);
                    Canvas.ForceUpdateCanvases();
                    RaycastAndClickButton(_canvas!, slot5);
                    for (int f = 0; f < 60; f++)
                    {
                        int c = 0;
                        foreach (var env in _channel.SentEnvelopes) if (env.MessageType == MessageType.Command) c++;
                        if (GetUnresolvedOutboxCount() > 0 && c > cmdCountBeforeA3) break;
                        yield return null;
                    }
                    Assert.IsTrue(reconciler.TryBeginAttempt(_presenter, preClaimView, PlayerActionKind.DiscardTile, 19u, false, out V3PendingActionAttempt? attemptA3, out string beginFailA3),
                        $"step4 TryBeginAttempt failed: {beginFailA3}, outbox={GetUnresolvedOutboxCount()}, interactable={slot5.interactable}, pending={_presenter.InteractionState.Pending?.Intent.Kind}, sel={_presenter.InteractionState.Selection.HasSelection}, dec={_presenter.LatestView?.Own?.Decision?.DecisionId}, disabled5={v3.CurrentState?.HandDisabled[5]}");
                    Envelope sentA3 = null!;
                    foreach (var env in _channel.SentEnvelopes) if (env.MessageType == MessageType.Command) sentA3 = env;
                    var appliedA3 = sentA3.Clone();
                    appliedA3.Command = null;
                    appliedA3.MessageType = MessageType.Receipt;
                    appliedA3.Receipt = new Mahjong.Contracts.Wire.Receipt
                    {
                        Status = Mahjong.Contracts.Wire.ReceiptStatus.Applied,
                        CommandVersion = 4,
                        EventSeq = 104,
                        EvaluatedStateVersion = 3
                    };
                    _channel.EnqueueEnvelope(appliedA3);
                    yield return PumpAndDispatch();

                    var claimedSnap = CreatePlayerPushEnvelope(stateVersion: 4, eventSeq: 105, projectionSeq: 4).PlayerUpdate.Snapshot;
                    claimedSnap.PublicView.Board.Players[0].Discards.Add(new DiscardView { TileId = 44, TurnNumber = 1, Tsumogiri = true });
                    claimedSnap.PrivateView.Decision.DecisionId = "dec_after_pon_4";
                    // Note: Seat 0 river intentionally has NO 19u because Seat 1 claimed it via PonDeclared!
                    claimedSnap.PublicView.Board.Players[1].Melds.Add(new MeldView { Type = MeldType.Pon, FromSeat = 0, CalledTileId = 19, TileIds = { 16, 17, 19 } });
                    _channel.EnqueueEnvelope(B2bTypedPush(
                        claimedSnap, 3, 4, false,
                        B2bEvent(104, 0, WireEventType.TileDiscarded, EventVisibility.Public, 4,
                            e => e.TileDiscarded = new TileDiscarded { TurnNumber = 2, Player = 0, TileId = 19, Tsumogiri = false }),
                        B2bEvent(105, 0, WireEventType.PonDeclared, EventVisibility.Public, 4,
                            e => e.PonDeclared = new PonDeclared
                            {
                                TurnNumber = 2,
                                Player = 1,
                                FromPlayer = 0,
                                Meld = new MeldView { Type = MeldType.Pon, FromSeat = 0, CalledTileId = 19, TileIds = { 16, 17, 19 } }
                            })));
                    yield return PumpAndDispatch();

                    Assert.IsTrue(
                        reconciler.TryReconcile(attemptA3!, _presenter.LatestView, out V3ReconciledActionEvidence? claimedEv, out string? claimedFail),
                        $"Claimed discard with matching TileDiscarded + PonDeclared must reconcile: {claimedFail}");
                    Assert.IsNull(claimedFail);
                    StringAssert.Contains("claimed:PonDeclared:bySeat=1:calledTile=19", claimedEv!.PublicProof);
                }
                finally
                {
                    _coordinator.ReceiptResolved -= OnCoordReceipt;
                    _coordinator.Changed -= OnCoordChanged;
                }
            }
            finally
            {
                LocalLiteRunContext.ResetForTest();
            }
        }

        [UnityTest]
        public IEnumerator LiteMenu_CharacterButtonsAndPlayButton_AreIndependentRaycastTargets_AndOctopusStartsLocalGame()
        {
            foreach (AppRoot existing in UnityEngine.Object.FindObjectsByType<AppRoot>(
                         FindObjectsInactive.Include,
                         FindObjectsSortMode.None))
            {
                UnityEngine.Object.DestroyImmediate(existing.gameObject);
            }

            var root = AppRoot.EnsureInitialized(new AppConfig { localLiteMode = true });
            Task<bool> loadTask = root.Router.LoadAsync(SceneId.Menu);
            while (!loadTask.IsCompleted) yield return null;
            Assert.IsTrue(loadTask.Result, "Failed to load real Menu scene");
            yield return null;
            Canvas.ForceUpdateCanvases();

            var menu = UnityEngine.Object.FindFirstObjectByType<MenuPresenter>();
            Assert.IsNotNull(menu, "MenuPresenter must exist in Menu scene");
            var canvas = menu!.GetComponentInParent<Canvas>();
            Assert.IsNotNull(canvas, "Menu Canvas must exist");

            var recordingNav = new RecordingLiteMenuNavigation();
            menu.Initialize(recordingNav, true);
            yield return null;
            Canvas.ForceUpdateCanvases();

            Button[] canvasButtons = canvas!.GetComponentsInChildren<Button>(true);
            Button playButton = Array.Find(canvasButtons, b => b.name == "PlayButton")!;
            Button testButton = Array.Find(canvasButtons, b => b.name == "LocalLiteTestButton")!;
            Button quitButton = Array.Find(canvasButtons, b => b.name == "QuitButton")!;
            Button characterMenuButton = Array.Find(canvasButtons, b => b.name == "LocalLiteCharacterMenuButton")!;
            Button playerBtn = Array.Find(canvasButtons, b => b.name == "LocalLiteCharacter-player")!;
            Button octopusBtn = Array.Find(canvasButtons, b => b.name == "LocalLiteCharacter-octopus")!;
            Assert.IsNotNull(playButton);
            Assert.IsNotNull(testButton);
            Assert.IsNotNull(quitButton);
            Assert.IsNotNull(characterMenuButton);
            Assert.IsNotNull(playerBtn);
            Assert.IsNotNull(octopusBtn);
            Assert.IsFalse(playerBtn.gameObject.activeInHierarchy);
            Assert.IsFalse(octopusBtn.gameObject.activeInHierarchy);

            foreach (Button target in new[] { playButton, testButton, quitButton, characterMenuButton })
            {
                Vector2 center = ButtonScreenCenter(canvas!, target);
                Assert.IsTrue(
                    RaycastHitsTarget(center, target.gameObject, out var hits),
                    $"Expected raycast at {center} on {target.name}, actual top={(hits.Count > 0 ? hits[0].gameObject.name : "<none>")}");
            }

            RaycastAndClickButton(canvas!, characterMenuButton);
            yield return null;
            Assert.IsTrue(playerBtn.gameObject.activeInHierarchy);
            Assert.IsTrue(octopusBtn.gameObject.activeInHierarchy);
            foreach (Button target in new[] { playerBtn, octopusBtn })
            {
                Vector2 center = ButtonScreenCenter(canvas!, target);
                Assert.IsTrue(
                    RaycastHitsTarget(center, target.gameObject, out var hits),
                    $"Expected raycast at {center} on {target.name}, actual top={(hits.Count > 0 ? hits[0].gameObject.name : "<none>" )}");
            }

            // The picker closes after each choice; reopen it for each real pointer selection.
            RaycastAndClickButton(canvas!, octopusBtn);
            yield return null;
            RaycastAndClickButton(canvas!, characterMenuButton);
            yield return null;
            RaycastAndClickButton(canvas!, playerBtn);
            yield return null;
            RaycastAndClickButton(canvas!, characterMenuButton);
            yield return null;
            RaycastAndClickButton(canvas!, octopusBtn);
            yield return null;

            RaycastAndClickButton(canvas!, playButton);
            yield return null;
            Assert.AreEqual("octopus", recordingNav.StartedCharacterId);
            Assert.IsNull(recordingNav.StartedScenarioId);

            foreach (AppRoot existing in UnityEngine.Object.FindObjectsByType<AppRoot>(
                         FindObjectsInactive.Include,
                         FindObjectsSortMode.None))
            {
                UnityEngine.Object.DestroyImmediate(existing.gameObject);
            }
        }

        [UnityTest]
        public IEnumerator R4FormalProbe05_RebindToCurrentNonBaselineMustResume()
        {
            yield return LoadAndBindTableSceneAsync();
            var snap = CreatePlayerBaselineEnvelope(stateVersion: 2).SyncResponse.Player;
            snap.Cursor.ProjectionSeq = 2;
            _presenter!.OnSessionViewChanged(this, FormalProbeView(snap));
            snap.StateVersion = 3;
            snap.Cursor.ProjectionSeq = 3;
            _presenter.Bind(_coordinator, _mockNav, new FormalSessionSnapshotView(FormalProbeView(snap)));
            Assert.AreEqual(3UL, _presenter.LatestView!.Identity.StateVersion);
            snap.StateVersion = 4;
            snap.Cursor.ProjectionSeq = 4;
            _presenter.OnSessionViewChanged(this, FormalProbeView(snap));
            Assert.AreEqual(4UL, _presenter.LatestView!.Identity.StateVersion, "rebind froze confirmation; queue=" + _presenter.AnimationQueue.LastRejection);
            snap.StateVersion = 5;
            snap.Cursor.ProjectionSeq = 5;
            _presenter.OnSessionViewChanged(this, FormalProbeView(snap));
            Assert.AreEqual(5UL, _presenter.LatestView!.Identity.StateVersion, "subsequent diff after rebind frozen; queue=" + _presenter.AnimationQueue.LastRejection);
        }

        [UnityTest]
        public IEnumerator R5FormalProbe01_ExpiredSleeveOfferMustCloseOnDuplicateRedraw()
        {
            yield return LoadAndBindTableSceneAsync(false);
            var snap = CreatePlayerBaselineEnvelope(stateVersion: 2, hasDecision: false).SyncResponse.Player;
            snap.Cursor.ProjectionSeq = 2;
            snap.PrivateView.Cheat.SleeveBloom = new SleeveBloomView
            {
                OfferId = "expiry_sleeve_01",
                Mode = "IMMEDIATE",
                DrawKind = SleeveBloomDrawKind.Normal,
                FirstTileId = 0,
                SecondTileId = 4,
                HasDeadline = true,
                DeadlineRemainingMs = 300
            };
            _presenter!.OnSessionViewChanged(this, FormalProbeView(snap));
            _presenter.OpenSleeveBloomDialog();
            var dialog = FormalField<GameObject>("_sleeveBloomDialog");
            Assert.IsTrue(dialog.activeInHierarchy);
            yield return new WaitForSecondsRealtime(0.5f);
            _presenter.OnSessionViewChanged(this, FormalProbeView(snap));
            Assert.IsTrue(_presenter.LatestView!.Own!.Cheat!.ImmediateSleeveBloom!.Countdown!.IsExpired(FormalField<ITableClientClock>("_clientClock").MonotonicMilliseconds), "precondition: model deadline expired");
            Assert.IsFalse(dialog.activeInHierarchy, "expired sleeve dialog survives duplicate confirmed snapshot");

            // Negative assertion: clicking choice on expired offer must not submit command to outbox
            _presenter.OnSleeveChoiceClicked(SleeveBloomChoice.First);
            for (int i = 0; i < 20; i++) yield return null;
            Assert.AreEqual(0, GetUnresolvedOutboxCount(), "expired sleeve choice must not submit intent to outbox");
        }

        [UnityTest]
        public IEnumerator R5FormalProbe02_ExpiredBeamOfferMustCloseOnDuplicateRedraw()
        {
            yield return LoadAndBindTableSceneAsync(false);
            var snap = CreatePlayerBaselineEnvelope(stateVersion: 2, hasDecision: false).SyncResponse.Player;
            snap.Cursor.ProjectionSeq = 2;
            snap.PrivateView.Cheat.BeamSwap = new BeamSwapView
            {
                OfferId = "expiry_beam_01",
                HasDeadline = true,
                DeadlineRemainingMs = 300
            };
            snap.PrivateView.Cheat.BeamSwap.SelectableHandTileIds.Add(0);
            snap.PrivateView.Cheat.BeamSwap.Candidates.Add(new BeamSwapCandidateView { Slot = 0, SlotKind = BeamSwapSlotKind.Wall, SlotIndex = 0, TileId = 36 });
            _presenter!.OnSessionViewChanged(this, FormalProbeView(snap));
            _presenter.OpenBeamSwapDialog();
            var dialog = FormalField<GameObject>("_beamSwapDialog");
            Assert.IsTrue(dialog.activeInHierarchy);
            yield return new WaitForSecondsRealtime(0.5f);
            _presenter.OnSessionViewChanged(this, FormalProbeView(snap));
            Assert.IsTrue(_presenter.LatestView!.Own!.Cheat!.BeamSwap!.Countdown!.IsExpired(FormalField<ITableClientClock>("_clientClock").MonotonicMilliseconds), "precondition: model deadline expired");
            Assert.IsFalse(dialog.activeInHierarchy, "expired beam dialog survives duplicate confirmed snapshot");

            // Negative assertion: clicking confirm or keep original on expired offer must not submit command to outbox
            _presenter.OnHandTileClicked(0);
            _presenter.OnBeamSlotClicked(0);
            _presenter.OnConfirmBeamSwapClicked();
            _presenter.OnKeepBeamOriginalClicked();
            for (int i = 0; i < 20; i++) yield return null;
            Assert.AreEqual(0, GetUnresolvedOutboxCount(), "expired beam choice must not submit intent to outbox");
        }

        [UnityTest]
        public IEnumerator R5FormalProbe03_MonotonicTimePassageMustCloseExpiredOffersWithoutNewSnapshots()
        {
            yield return LoadAndBindTableSceneAsync(false);
            var snap = CreatePlayerBaselineEnvelope(stateVersion: 2, hasDecision: false).SyncResponse.Player;
            snap.Cursor.ProjectionSeq = 2;
            snap.PrivateView.Cheat.SleeveBloom = new SleeveBloomView
            {
                OfferId = "expiry_time_passage_sleeve",
                Mode = "IMMEDIATE",
                DrawKind = SleeveBloomDrawKind.Normal,
                FirstTileId = 0,
                SecondTileId = 4,
                HasDeadline = true,
                DeadlineRemainingMs = 300
            };
            snap.PrivateView.Cheat.BeamSwap = new BeamSwapView
            {
                OfferId = "expiry_time_passage_beam",
                HasDeadline = true,
                DeadlineRemainingMs = 300
            };
            snap.PrivateView.Cheat.BeamSwap.SelectableHandTileIds.Add(0);
            snap.PrivateView.Cheat.BeamSwap.Candidates.Add(new BeamSwapCandidateView { Slot = 0, SlotKind = BeamSwapSlotKind.Wall, SlotIndex = 0, TileId = 36 });
            _presenter!.OnSessionViewChanged(this, FormalProbeView(snap));

            // Open sleeve dialog and wait for natural expiration via Update()
            _presenter.OpenSleeveBloomDialog();
            var sleeveDialog = FormalField<GameObject>("_sleeveBloomDialog");
            Assert.IsTrue(sleeveDialog.activeInHierarchy);
            yield return new WaitForSecondsRealtime(0.5f);
            Assert.IsFalse(sleeveDialog.activeInHierarchy, "sleeve dialog must auto-close on monotonic deadline expiration via Update()");

            // Open beam dialog with fresh offer
            snap.StateVersion = 3;
            snap.Cursor.ProjectionSeq = 3;
            snap.PrivateView.Cheat.BeamSwap.OfferId = "expiry_time_passage_beam_2";
            snap.PrivateView.Cheat.BeamSwap.DeadlineRemainingMs = 300;
            _presenter.OnSessionViewChanged(this, FormalProbeView(snap));
            _presenter.OpenBeamSwapDialog();
            _presenter.OnHandTileClicked(0);
            _presenter.OnBeamSlotClicked(0);
            var beamDialog = FormalField<GameObject>("_beamSwapDialog");
            Assert.IsTrue(beamDialog.activeInHierarchy);
            yield return new WaitForSecondsRealtime(0.5f);
            Assert.IsFalse(beamDialog.activeInHierarchy, "beam dialog must auto-close on monotonic deadline expiration via Update()");
            Assert.IsNull(FormalField<uint?>("_selectedBeamHandTile"), "beam hand tile selection must be cleared upon expiration");
            Assert.IsNull(FormalField<PlayerBeamSwapCandidateState?>("_selectedBeamCandidate"), "beam candidate selection must be cleared upon expiration");
        }

        [UnityTest]
        public IEnumerator R5FormalProbe04_UnexpiredCheatOffersMustRemainOpenAcrossPublicDiffAndCursorAdvance()
        {
            yield return LoadAndBindTableSceneAsync(false);
            var snap = CreatePlayerBaselineEnvelope(stateVersion: 2, hasDecision: false).SyncResponse.Player;
            snap.Cursor.ProjectionSeq = 2;
            snap.PrivateView.Cheat.SleeveBloom = new SleeveBloomView
            {
                OfferId = "long_lived_sleeve",
                Mode = "IMMEDIATE",
                DrawKind = SleeveBloomDrawKind.Normal,
                FirstTileId = 0,
                SecondTileId = 4,
                HasDeadline = true,
                DeadlineRemainingMs = 15000
            };
            _presenter!.OnSessionViewChanged(this, FormalProbeView(snap));
            _presenter.OpenSleeveBloomDialog();
            var sleeveDialog = FormalField<GameObject>("_sleeveBloomDialog");
            Assert.IsTrue(sleeveDialog.activeInHierarchy);

            // Advance cursor and public board state
            snap.StateVersion = 3;
            snap.Cursor.ProjectionSeq = 3;
            snap.PublicView.Board.WallRemaining = 65;
            _presenter.OnSessionViewChanged(this, FormalProbeView(snap));
            Assert.IsTrue(sleeveDialog.activeInHierarchy, "unexpired sleeve dialog must remain open across non-decision public updates");

            // Negative: expired offer cannot be re-opened
            var expiredSnap = CreatePlayerBaselineEnvelope(stateVersion: 4, hasDecision: false).SyncResponse.Player;
            expiredSnap.Cursor.ProjectionSeq = 4;
            expiredSnap.PrivateView.Cheat.SleeveBloom = new SleeveBloomView
            {
                OfferId = "already_expired_sleeve",
                Mode = "IMMEDIATE",
                DrawKind = SleeveBloomDrawKind.Normal,
                FirstTileId = 0,
                SecondTileId = 4,
                HasDeadline = true,
                DeadlineRemainingMs = 0
            };
            _presenter.OnSessionViewChanged(this, FormalProbeView(expiredSnap));
            _presenter.OpenSleeveBloomDialog();
            Assert.IsFalse(sleeveDialog.activeInHierarchy, "expired offer with 0 remaining ms must not open");
        }

        private static EventEnvelope B2bEvent(
            ulong eventSeq,
            uint ordinal,
            WireEventType type,
            EventVisibility visibility,
            ulong commandVersion,
            Action<EventEnvelope> body)
        {
            var envelope = new EventEnvelope
            {
                EventSchemaVersion = ProtocolConstants.EventSchemaVersion,
                EventSeq = eventSeq,
                CommandVersion = commandVersion,
                EventOrdinal = ordinal,
                EventType = type,
                Visibility = visibility
            };
            body(envelope);
            return envelope;
        }

        private static Envelope B2bTypedPush(
            PlayerSnapshot snapshot,
            ulong fromProjection,
            ulong toProjection,
            bool isFullSnapshot,
            params EventEnvelope[] events)
        {
            var update = new PlayerUpdate
            {
                Snapshot = snapshot,
                FromCursor = isFullSnapshot
                    ? null
                    : new Mahjong.Contracts.Wire.StreamCursor { StreamVersion = 1, ProjectionSeq = fromProjection },
                Cursor = new Mahjong.Contracts.Wire.StreamCursor { StreamVersion = 1, ProjectionSeq = toProjection },
                IsFullSnapshot = isFullSnapshot
            };
            for (int i = 0; i < events.Length; i++)
            {
                update.VisibleEvents.Add(events[i]);
            }

            return new Envelope
            {
                ProtocolMajor = ProtocolConstants.Major,
                ProtocolMinor = ProtocolConstants.Minor,
                RulesetVersion = ProtocolConstants.RulesetVersion,
                ProjectionVersion = ProtocolConstants.ProjectionVersion,
                MessageType = MessageType.PlayerUpdate,
                SessionId = "session_table_1",
                RoomId = "room_table_1",
                SeatId = 0,
                BindingEpoch = 1,
                PlayerUpdate = update
            };
        }

        private IEnumerator PumpAndDispatch()
        {
            var pump = _session!.PumpOnceAsync(CancellationToken.None);
            while (!pump.IsCompleted) yield return null;
            Assert.IsFalse(pump.IsFaulted, pump.Exception?.ToString());
            for (int i = 0; i < 40; i++)
            {
                _dispatcher!.Update();
                yield return null;
            }
        }

        private IEnumerator SendTypedDiscard(
            ulong stateVersion,
            ulong eventSeq,
            ulong fromProjection,
            ulong toProjection,
            uint tileId)
        {
            PlayerSnapshot snapshot = _session!.PlayerSnapshot!.Clone();
            snapshot.StateVersion = stateVersion;
            snapshot.EventSeq = eventSeq;
            snapshot.Cursor = new Mahjong.Contracts.Wire.StreamCursor
            {
                StreamVersion = 1,
                ProjectionSeq = toProjection
            };
            snapshot.PublicView.Board.Players[1].Discards.Add(new DiscardView
            {
                TileId = tileId,
                TurnNumber = (uint)stateVersion,
                Tsumogiri = false
            });

            Envelope push = B2bTypedPush(
                snapshot,
                fromProjection,
                toProjection,
                false,
                B2bEvent(eventSeq, 0, WireEventType.TileDiscarded, EventVisibility.Public, stateVersion,
                    e => e.TileDiscarded = new TileDiscarded
                    {
                        TurnNumber = (uint)stateVersion,
                        Player = 1,
                        TileId = tileId
                    }));
            _channel!.EnqueueEnvelope(push);
            yield return PumpAndDispatch();
        }

        [UnityTest]
        public IEnumerator B2bFormalProbe01_RealTypedBatchAnimatesOnceAndSuppressesSnapshotDouble()
        {
            yield return LoadAndBindTableSceneAsync();
            Assert.IsNotNull(_presenter);
            Assert.IsNotNull(_session);
            // Keep the queue deterministic: the normal MonoBehaviour Update
            // would dequeue one animation before the assertion.
            _presenter!.enabled = false;

            PlayerSnapshot snapshot = CreatePlayerPushEnvelope(stateVersion: 2, eventSeq: 106, projectionSeq: 2).PlayerUpdate.Snapshot;
            snapshot.PublicView.Board.Players[1].Discards.Add(new DiscardView
            {
                TileId = 44,
                TurnNumber = 2,
                Tsumogiri = false
            });
            snapshot.PrivateView.DrawnTileId = 27;

            Envelope push = B2bTypedPush(
                snapshot,
                1,
                2,
                false,
                B2bEvent(106, 0, WireEventType.TileDiscarded, EventVisibility.Public, 2,
                    e => e.TileDiscarded = new TileDiscarded { TurnNumber = 2, Player = 1, TileId = 44 }),
                B2bEvent(106, 1, WireEventType.TileDrawn, EventVisibility.Private, 2,
                    e => e.TileDrawn = new TileDrawn { TurnNumber = 2, Player = 0, TileId = 27, WallRemaining = 67 }));
            _channel!.EnqueueEnvelope(push);
            yield return PumpAndDispatch();

            Assert.IsNotNull(_presenter!.LastVisibleEventMapping, "real typed batch must reach the presenter");
            Assert.True(_presenter.LastVisibleEventMapping!.Accepted, _presenter.LastVisibleEventMapping.Code);
            Assert.AreEqual(2, _presenter.LastVisibleEventMapping.AnimatedEvents.Count);
            Assert.AreEqual(2, _presenter.AnimationQueue.PendingCount,
                "the same snapshot discard/draw must not be replayed by the snapshot difference; rejected=" +
                _presenter.AnimationQueue.LastRejection + "; events=" + string.Join(",", System.Linq.Enumerable.Select(_presenter.LastVisibleEventMapping.AnimatedEvents, e => e.Kind + "@" + e.EventSeq + "/" + e.EventOrdinal)));

            typeof(TablePresenter).GetMethod("UpdateAnimationBanner", BindingFlags.NonPublic | BindingFlags.Instance)!.Invoke(_presenter, null);
            var banner = FormalField<TextMeshProUGUI>("_animationBannerText");
            Assert.IsTrue(banner.gameObject.activeSelf);
            StringAssert.Contains("1", banner.text);
            Assert.IsNotEmpty(banner.text, "the renderer banner must show the confirmed animation");

            var remaining = _presenter.AnimationQueue.Drain();
            Assert.AreEqual(1, remaining.Count);
            Assert.AreEqual(TableAnimationKind.Draw, remaining[0].Kind);
            Assert.AreEqual(27U, remaining[0].TileId);
            CaptureScreen("11_b2b_typed_event_animation.png");
        }

        [UnityTest]
        public IEnumerator B2bFormalProbe02_FullBaselineEventsNeverAnimateAndResetClearsQueue()
        {
            yield return LoadAndBindTableSceneAsync();
            PlayerSnapshot snapshot = CreatePlayerPushEnvelope(stateVersion: 2, eventSeq: 106, projectionSeq: 2, isFullSnapshot: true).PlayerUpdate.Snapshot;
            snapshot.PublicView.Board.Players[1].Discards.Add(new DiscardView
            {
                TileId = 44,
                TurnNumber = 2,
                Tsumogiri = false
            });
            Envelope baselinePush = B2bTypedPush(
                snapshot,
                0,
                2,
                true,
                B2bEvent(106, 0, WireEventType.TileDiscarded, EventVisibility.Public, 2,
                    e => e.TileDiscarded = new TileDiscarded { TurnNumber = 2, Player = 1, TileId = 44 }));
            _channel!.EnqueueEnvelope(baselinePush);
            yield return PumpAndDispatch();

            Assert.IsNull(_presenter!.LastVisibleEventMapping, "baseline events are reconciliation only");
            Assert.AreEqual(0, _presenter.AnimationQueue.PendingCount, "baseline event must not be replayed as animation");
            typeof(TablePresenter).GetMethod("UpdateAnimationBanner", BindingFlags.NonPublic | BindingFlags.Instance)!.Invoke(_presenter, null);
            var banner = FormalField<TextMeshProUGUI>("_animationBannerText");
            Assert.IsFalse(banner.gameObject.activeSelf);
        }

        [UnityTest]
        public IEnumerator B2bFormalProbe03_HistoricalEmptyIncrementalMustNotUseSnapshotFallback()
        {
            yield return LoadAndBindTableSceneAsync();
            _presenter!.enabled = false;

            // A full baseline establishes event watermark 120.
            PlayerSnapshot baseline = CreatePlayerPushEnvelope(
                stateVersion: 22,
                eventSeq: 120,
                projectionSeq: 2,
                isFullSnapshot: true).PlayerUpdate.Snapshot;
            _channel!.EnqueueEnvelope(B2bTypedPush(baseline, 0, 2, true));
            yield return PumpAndDispatch();
            Assert.AreEqual(0, _presenter.AnimationQueue.PendingCount);

            // The confirmed snapshot advances, but its event at/below the
            // watermark is filtered by the real Client (Events=0,
            // PlayableEvents=0). It still must not be replayed by the snapshot
            // difference fallback.
            PlayerSnapshot staleIncrement = _session!.PlayerSnapshot!.Clone();
            staleIncrement.StateVersion = 23;
            staleIncrement.EventSeq = 120;
            staleIncrement.Cursor = new Mahjong.Contracts.Wire.StreamCursor
            {
                StreamVersion = 1,
                ProjectionSeq = 3
            };
            staleIncrement.PublicView.Board.Players[1].Discards.Add(new DiscardView
            {
                TileId = 44,
                TurnNumber = 23,
                Tsumogiri = false
            });
            _channel.EnqueueEnvelope(B2bTypedPush(
                staleIncrement,
                2,
                3,
                false,
                B2bEvent(120, 0, WireEventType.TileDiscarded, EventVisibility.Public, 23,
                    e => e.TileDiscarded = new TileDiscarded { TurnNumber = 23, Player = 1, TileId = 44 })));
            yield return PumpAndDispatch();

            Assert.AreEqual(23UL, _presenter.LatestView!.Identity.StateVersion,
                "the accepted empty-playable incremental must still advance the confirmed view");
            Assert.IsNotNull(_presenter.LastVisibleEventMapping,
                "a real incremental batch must use the typed path even with zero playable events");
            Assert.True(_presenter.LastVisibleEventMapping!.Accepted, _presenter.LastVisibleEventMapping.Code);
            Assert.AreEqual(0, _presenter.LastVisibleEventMapping.AnimatedEvents.Count);
            Assert.AreEqual(0, _presenter.AnimationQueue.PendingCount,
                "historical filtered event must not animate through snapshot difference; rejected=" +
                _presenter.AnimationQueue.LastRejection);
            typeof(TablePresenter).GetMethod("UpdateAnimationBanner", BindingFlags.NonPublic | BindingFlags.Instance)!.Invoke(_presenter, null);
            var banner = FormalField<TextMeshProUGUI>("_animationBannerText");
            Assert.IsFalse(banner.gameObject.activeSelf);
        }

        [UnityTest]
        public IEnumerator B2bFormalProbe04_PauseMustHideQueuedAndDisplayedAnimationAndFenceLateCallbacks()
        {
            yield return LoadAndBindTableSceneAsync();
            _presenter!.enabled = false;

            yield return SendTypedDiscard(2, 102, 1, 2, 44);
            Assert.AreEqual(1, _presenter.AnimationQueue.PendingCount);
            typeof(TablePresenter).GetMethod("UpdateAnimationBanner", BindingFlags.NonPublic | BindingFlags.Instance)!.Invoke(_presenter, null);
            var banner = FormalField<TextMeshProUGUI>("_animationBannerText");
            Assert.IsTrue(banner.gameObject.activeSelf);

            yield return SendTypedDiscard(3, 103, 2, 3, 45);
            Assert.AreEqual(1, _presenter.AnimationQueue.PendingCount, "second confirmed action is queued while the first banner shows");

            _presenter.SendMessage("OnApplicationPause", true, SendMessageOptions.DontRequireReceiver);
            Assert.AreEqual(0, _presenter.AnimationQueue.PendingCount, "pause must clear pending confirmed animation");
            Assert.IsFalse(banner.gameObject.activeInHierarchy, "pause must hide the displayed animation banner immediately");

            // A completed late callback while paused must not update the
            // presenter or repopulate the queue.
            yield return SendTypedDiscard(4, 104, 3, 4, 46);
            Assert.AreEqual(3UL, _presenter.LatestView!.Identity.StateVersion, "paused presenter must not consume late confirmed views");
            Assert.AreEqual(0, _presenter.AnimationQueue.PendingCount);
            Assert.IsFalse(banner.gameObject.activeInHierarchy);

            _presenter.SendMessage("OnApplicationPause", false, SendMessageOptions.DontRequireReceiver);
            Assert.AreEqual(4UL, _presenter.LatestView!.Identity.StateVersion, "resume must re-render the current accepted state");
            Assert.AreEqual(0, _presenter.AnimationQueue.PendingCount, "resume must not replay the pre-pause batch");
            Assert.IsNull(_presenter.LastVisibleEventMapping);
            Assert.IsFalse(banner.gameObject.activeInHierarchy);
            typeof(TablePresenter).GetMethod("UpdateAnimationBanner", BindingFlags.NonPublic | BindingFlags.Instance)!.Invoke(_presenter, null);
            Assert.IsFalse(banner.gameObject.activeSelf);

            // A genuinely new action after resume plays exactly once.
            yield return SendTypedDiscard(5, 105, 4, 5, 47);
            Assert.IsTrue(_presenter.LastVisibleEventMapping!.Accepted, _presenter.LastVisibleEventMapping.Code);
            Assert.AreEqual(1, _presenter.AnimationQueue.PendingCount);
            typeof(TablePresenter).GetMethod("UpdateAnimationBanner", BindingFlags.NonPublic | BindingFlags.Instance)!.Invoke(_presenter, null);
            Assert.IsTrue(banner.gameObject.activeSelf);
            Assert.IsNotEmpty(banner.text);
        }

        [UnityTest]
        public IEnumerator B2bFormalProbe05_FocusLossMustHideQueuedAndDisplayedAnimationAndFenceLateCallbacks()
        {
            yield return LoadAndBindTableSceneAsync();
            _presenter!.enabled = false;

            yield return SendTypedDiscard(2, 102, 1, 2, 44);
            typeof(TablePresenter).GetMethod("UpdateAnimationBanner", BindingFlags.NonPublic | BindingFlags.Instance)!.Invoke(_presenter, null);
            var banner = FormalField<TextMeshProUGUI>("_animationBannerText");
            Assert.IsTrue(banner.gameObject.activeSelf);

            yield return SendTypedDiscard(3, 103, 2, 3, 45);
            _presenter.SendMessage("OnApplicationFocus", false, SendMessageOptions.DontRequireReceiver);
            Assert.AreEqual(0, _presenter.AnimationQueue.PendingCount);
            Assert.IsFalse(banner.gameObject.activeInHierarchy);

            yield return SendTypedDiscard(4, 104, 3, 4, 46);
            Assert.AreEqual(3UL, _presenter.LatestView!.Identity.StateVersion);
            Assert.AreEqual(0, _presenter.AnimationQueue.PendingCount);
            Assert.IsFalse(banner.gameObject.activeInHierarchy);

            _presenter.SendMessage("OnApplicationFocus", true, SendMessageOptions.DontRequireReceiver);
            Assert.AreEqual(4UL, _presenter.LatestView!.Identity.StateVersion);
            Assert.AreEqual(0, _presenter.AnimationQueue.PendingCount);
            Assert.IsNull(_presenter.LastVisibleEventMapping);
            typeof(TablePresenter).GetMethod("UpdateAnimationBanner", BindingFlags.NonPublic | BindingFlags.Instance)!.Invoke(_presenter, null);
            Assert.IsFalse(banner.gameObject.activeSelf);

            yield return SendTypedDiscard(5, 105, 4, 5, 47);
            Assert.IsTrue(_presenter.LastVisibleEventMapping!.Accepted, _presenter.LastVisibleEventMapping.Code);
            Assert.AreEqual(1, _presenter.AnimationQueue.PendingCount);
            typeof(TablePresenter).GetMethod("UpdateAnimationBanner", BindingFlags.NonPublic | BindingFlags.Instance)!.Invoke(_presenter, null);
            Assert.IsTrue(banner.gameObject.activeSelf);
        }

        private IEnumerator RunPendingCaptureLifecycleScenario(
            bool pause,
            bool focus,
            bool releaseBeforeBoundary,
            bool rebindWhileSuspended,
            bool acceptAfterSuspend)
        {
            yield return LoadAndBindTableSceneAsync();
            _presenter!.enabled = false;

            SessionCoordinator seedCoordinator = _coordinator!;
            var gate = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            int captures = 0;
            var delayedCoordinator = new SessionCoordinator(
                _session,
                _queue,
                _channel,
                _dispatcher!,
                new AppConfig(),
                1,
                async () =>
                {
                    int call = Interlocked.Increment(ref captures);
                    if (call == 1)
                    {
                        await gate.Task;
                    }

                    return await _queue!.CaptureAsync(CancellationToken.None);
                });
            _coordinator = delayedCoordinator;
            _presenter.Bind(delayedCoordinator, _mockNav, delayedCoordinator, () => _mockNav!.OpenSettlement());

            // Seed the new coordinator with the already-authorized baseline
            // produced by the real Client/Coordinator before any lifecycle or
            // capture assertion. This avoids conflating the first private view
            // (authorizationChanged) with the lifecycle fence under test.
            delayedCoordinator.Publish(1, seedCoordinator.Current);
            for (int i = 0; i < 20; i++)
            {
                _dispatcher!.Update();
                yield return null;
            }

            Assert.IsNotNull(_presenter.LatestView);
            Assert.AreEqual(1UL, _presenter.LatestView!.Identity.StateVersion,
                "authorized baseline precondition");
            Assert.IsTrue(_presenter.LatestView.Identity.IsPrivateAuthorized,
                "authorized baseline precondition");

            if (acceptAfterSuspend)
            {
                if (pause)
                {
                    _presenter.SendMessage("OnApplicationPause", true, SendMessageOptions.DontRequireReceiver);
                }

                if (focus)
                {
                    _presenter.SendMessage("OnApplicationFocus", false, SendMessageOptions.DontRequireReceiver);
                }
            }

            PlayerSnapshot oldSnapshot = _session!.PlayerSnapshot!.Clone();
            oldSnapshot.StateVersion = 2;
            oldSnapshot.EventSeq = 102;
            oldSnapshot.Cursor = new Mahjong.Contracts.Wire.StreamCursor { StreamVersion = 1, ProjectionSeq = 2 };
            oldSnapshot.PrivateView.DrawnTileId = 27;
            _channel!.EnqueueEnvelope(B2bTypedPush(
                oldSnapshot,
                1,
                2,
                false,
                B2bEvent(102, 0, WireEventType.TileDrawn, EventVisibility.Private, 2,
                    e => e.TileDrawn = new TileDrawn { TurnNumber = 2, Player = 0, TileId = 27, WallRemaining = 67 })));
            var oldPump = _session.PumpOnceAsync(CancellationToken.None);
            while (!oldPump.IsCompleted) yield return null;
            for (int i = 0; i < 30 && Volatile.Read(ref captures) == 0; i++)
            {
                yield return null;
            }

            Assert.GreaterOrEqual(Volatile.Read(ref captures), 1);
            Assert.AreEqual(1UL, _coordinator.Current.PlayerSnapshot!.StateVersion,
                "the old event is accepted but its capture is still pending");

            if (releaseBeforeBoundary)
            {
                gate.SetResult(true);
                for (int i = 0; i < 50; i++)
                {
                    PlayerSnapshot? current = _coordinator.Current.PlayerSnapshot;
                    if (current != null && current.StateVersion >= 2)
                    {
                        break;
                    }

                    yield return null;
                }

                Assert.IsNotNull(_coordinator.Current.PlayerSnapshot);
                Assert.AreEqual(2UL, _coordinator.Current.PlayerSnapshot!.StateVersion,
                    "capture has completed and published, but dispatcher has not delivered it");
            }

            if (!acceptAfterSuspend && pause)
            {
                _presenter.SendMessage("OnApplicationPause", true, SendMessageOptions.DontRequireReceiver);
            }

            if (!acceptAfterSuspend && focus)
            {
                _presenter.SendMessage("OnApplicationFocus", false, SendMessageOptions.DontRequireReceiver);
            }

            var banner = FormalField<TextMeshProUGUI>("_animationBannerText");
            Assert.AreEqual(0, _presenter.AnimationQueue.PendingCount, "lifecycle boundary must clear pending animation");
            Assert.IsFalse(banner.gameObject.activeInHierarchy, "lifecycle boundary must hide the animation banner");

            if (rebindWhileSuspended)
            {
                _presenter.Unbind();
                _presenter.Bind(delayedCoordinator, _mockNav, delayedCoordinator, () => _mockNav!.OpenSettlement());
            }

            if (pause)
            {
                _presenter.SendMessage("OnApplicationPause", false, SendMessageOptions.DontRequireReceiver);
            }

            if (focus)
            {
                _presenter.SendMessage("OnApplicationFocus", true, SendMessageOptions.DontRequireReceiver);
            }

            if (!releaseBeforeBoundary)
            {
                gate.SetResult(true);
            }

            for (int i = 0; i < 60; i++)
            {
                _dispatcher!.Update();
                yield return null;
            }

            Assert.AreEqual(2UL, _presenter.LatestView!.Identity.StateVersion,
                "the stale publication may advance state but may not be dropped or rolled back");
            Assert.AreEqual(0, _presenter.AnimationQueue.PendingCount,
                "the pre-lifecycle capture must not enqueue an old animation");
            Assert.IsNull(_presenter.LastVisibleEventMapping);
            typeof(TablePresenter).GetMethod("UpdateAnimationBanner", BindingFlags.NonPublic | BindingFlags.Instance)!.Invoke(_presenter, null);
            Assert.IsFalse(banner.gameObject.activeSelf);

            yield return SendTypedDiscard(3, 103, 2, 3, 45);
            Assert.IsTrue(_presenter.LastVisibleEventMapping!.Accepted, _presenter.LastVisibleEventMapping.Code);
            Assert.AreEqual(1, _presenter.AnimationQueue.PendingCount,
                "a genuinely new post-resume action must still play exactly once");
        }

        [UnityTest]
        public IEnumerator B2bFormalProbe07_PendingCaptureAcrossPauseMustNotReviveAnimation()
        {
            yield return RunPendingCaptureLifecycleScenario(pause: true, focus: false, releaseBeforeBoundary: false, rebindWhileSuspended: false, acceptAfterSuspend: false);
        }

        [UnityTest]
        public IEnumerator B2bFormalProbe08_PendingCaptureAcrossFocusLossMustNotReviveAnimation()
        {
            yield return RunPendingCaptureLifecycleScenario(pause: false, focus: true, releaseBeforeBoundary: false, rebindWhileSuspended: false, acceptAfterSuspend: false);
        }

        [UnityTest]
        public IEnumerator B2bFormalProbe09_PendingCaptureAcrossPauseAndFocusMustNotReviveAnimation()
        {
            yield return RunPendingCaptureLifecycleScenario(pause: true, focus: true, releaseBeforeBoundary: false, rebindWhileSuspended: false, acceptAfterSuspend: false);
        }

        [UnityTest]
        public IEnumerator B2bFormalProbe10_PublishedUndispatchedCaptureAcrossPauseMustNotReviveAnimation()
        {
            yield return RunPendingCaptureLifecycleScenario(pause: true, focus: false, releaseBeforeBoundary: true, rebindWhileSuspended: false, acceptAfterSuspend: false);
        }

        [UnityTest]
        public IEnumerator B2bFormalProbe11_PlainUnbindRebindPendingCaptureMustNotReviveAnimation()
        {
            yield return RunPendingCaptureLifecycleScenario(pause: false, focus: false, releaseBeforeBoundary: false, rebindWhileSuspended: true, acceptAfterSuspend: false);
        }

        [UnityTest]
        public IEnumerator B2bFormalProbe18_AcceptedDuringPausePendingCaptureMustNotReviveAnimation()
        {
            yield return RunPendingCaptureLifecycleScenario(pause: true, focus: false, releaseBeforeBoundary: false, rebindWhileSuspended: false, acceptAfterSuspend: true);
        }

        [UnityTest]
        public IEnumerator B2bFormalProbe19_AcceptedDuringFocusLossPendingCaptureMustNotReviveAnimation()
        {
            yield return RunPendingCaptureLifecycleScenario(pause: false, focus: true, releaseBeforeBoundary: false, rebindWhileSuspended: false, acceptAfterSuspend: true);
        }

        [UnityTest]
        public IEnumerator B2bFormalProbe20_AcceptedDuringPauseAndFocusPendingCaptureMustNotReviveAnimation()
        {
            yield return RunPendingCaptureLifecycleScenario(pause: true, focus: true, releaseBeforeBoundary: false, rebindWhileSuspended: false, acceptAfterSuspend: true);
        }

        private IEnumerator ReconnectBinding(
            string roomId,
            Role role,
            int seat,
            int bindingEpoch,
            ulong connectionEpoch,
            ulong ownerEpoch,
            PlayerSnapshot? player,
            bool dispatch = true)
        {
            var disconnect = _session!.DisconnectAsync(CancellationToken.None);
            while (!disconnect.IsCompleted) yield return null;
            var reopen = _session.OpenAsync(
                new TableSessionOpenRequest("ticket_1", "client_1"),
                CancellationToken.None);
            while (!reopen.IsCompleted) yield return null;

            Envelope welcome = PlayModeScriptedTableChannel.CreateWelcome(
                "session_table_1",
                roomId,
                role,
                seat,
                bindingEpoch);
            welcome.Welcome.ConnectionEpoch = connectionEpoch;
            welcome.Welcome.OwnerEpoch = ownerEpoch;
            welcome.Welcome.Scope.RoomId = roomId;
            _channel!.EnqueueEnvelope(welcome);
            var welcomePump = _session.PumpOnceAsync(CancellationToken.None);
            while (!welcomePump.IsCompleted) yield return null;

            string? correlation = _channel.SentEnvelopes[_channel.SentEnvelopes.Count - 1].CorrelationId;
            Envelope sync;
            if (role == Role.Player)
            {
                sync = CreatePlayerBaselineEnvelope(
                    sessionId: "session_table_1",
                    roomId: roomId,
                    seatId: seat,
                    stateVersion: 5,
                    eventSeq: 105,
                    correlationId: correlation);
                sync.BindingEpoch = (ulong)bindingEpoch;
                if (player != null)
                {
                    sync.SyncResponse.Player = player.Clone();
                }
            }
            else
            {
                sync = PlayModeScriptedTableChannel.CreatePublicSync(
                    "session_table_1",
                    roomId,
                    bindingEpoch,
                    68,
                    correlation);
                sync.SyncResponse.StateVersion = 2;
                sync.SyncResponse.EventSeq = 102;
                sync.SyncResponse.Public.StateVersion = 2;
                sync.SyncResponse.Public.EventSeq = 102;
                sync.SyncResponse.Public.Cursor = new Mahjong.Contracts.Wire.StreamCursor
                {
                    StreamVersion = 1,
                    ProjectionSeq = 2
                };
            }

            _channel.EnqueueEnvelope(sync);
            var syncPump = _session.PumpOnceAsync(CancellationToken.None);
            while (!syncPump.IsCompleted) yield return null;
            if (!dispatch)
            {
                yield break;
            }

            for (int i = 0; i < 50; i++)
            {
                _dispatcher!.Update();
                yield return null;
            }
        }

        [UnityTest]
        public IEnumerator B2bFormalProbe12_PrivateQueueThenSpectatorRebindMustClearRenderer()
        {
            yield return LoadAndBindTableSceneAsync();
            _presenter!.enabled = false;

            PlayerSnapshot draw = _session!.PlayerSnapshot!.Clone();
            draw.StateVersion = 2;
            draw.EventSeq = 102;
            draw.Cursor = new Mahjong.Contracts.Wire.StreamCursor { StreamVersion = 1, ProjectionSeq = 2 };
            draw.PrivateView.DrawnTileId = 27;
            _channel!.EnqueueEnvelope(B2bTypedPush(
                draw,
                1,
                2,
                false,
                B2bEvent(102, 0, WireEventType.TileDrawn, EventVisibility.Private, 2,
                    e => e.TileDrawn = new TileDrawn { TurnNumber = 2, Player = 0, TileId = 27, WallRemaining = 67 })));
            yield return PumpAndDispatch();
            Assert.AreEqual(1, _presenter.AnimationQueue.PendingCount);
            typeof(TablePresenter).GetMethod("UpdateAnimationBanner", BindingFlags.NonPublic | BindingFlags.Instance)!.Invoke(_presenter, null);
            var banner = FormalField<TextMeshProUGUI>("_animationBannerText");
            Assert.IsTrue(banner.gameObject.activeSelf, "private queue/banner must exist before the role boundary");

            yield return ReconnectBinding(
                "room_table_1",
                Role.Spectator,
                -1,
                2,
                2,
                2,
                null);

            Assert.AreEqual(TableConnectionState.Ready, _session.State, "spectator rebind session state");
            Assert.IsNotNull(_session.PublicSnapshot, "spectator rebind public baseline");
            Assert.AreEqual(Mahjong.Contracts.ProtocolRole.Spectator, _session.Binding!.Role, "real session role after spectator rebind");
            Assert.AreEqual(PlayerTableRole.Spectator, (PlayerTableRole)_coordinator.Current.Binding!.Role, "coordinator binding role after spectator rebind");
            Assert.AreEqual(PlayerTableRole.Spectator, _presenter.LatestView!.Identity.Role);
            Assert.IsFalse(_presenter.LatestView.Identity.IsPrivateAuthorized);
            Assert.IsNull(_presenter.LatestView.Own);
            Assert.AreEqual(0, _presenter.AnimationQueue.PendingCount, "role switch must clear the prior private queue");
            typeof(TablePresenter).GetMethod("UpdateAnimationBanner", BindingFlags.NonPublic | BindingFlags.Instance)!.Invoke(_presenter, null);
            Assert.IsFalse(banner.gameObject.activeSelf, "role switch must hide the prior private banner");
        }

        [UnityTest]
        public IEnumerator B2bFormalProbe13_PrivateQueueThenPrivateRevokeMustClearRenderer()
        {
            yield return LoadAndBindTableSceneAsync();
            _presenter!.enabled = false;

            PlayerSnapshot draw = _session!.PlayerSnapshot!.Clone();
            draw.StateVersion = 2;
            draw.EventSeq = 102;
            draw.Cursor = new Mahjong.Contracts.Wire.StreamCursor { StreamVersion = 1, ProjectionSeq = 2 };
            draw.PrivateView.DrawnTileId = 27;
            _channel!.EnqueueEnvelope(B2bTypedPush(
                draw,
                1,
                2,
                false,
                B2bEvent(102, 0, WireEventType.TileDrawn, EventVisibility.Private, 2,
                    e => e.TileDrawn = new TileDrawn { TurnNumber = 2, Player = 0, TileId = 27, WallRemaining = 67 })));
            yield return PumpAndDispatch();
            typeof(TablePresenter).GetMethod("UpdateAnimationBanner", BindingFlags.NonPublic | BindingFlags.Instance)!.Invoke(_presenter, null);
            var banner = FormalField<TextMeshProUGUI>("_animationBannerText");
            Assert.IsTrue(banner.gameObject.activeSelf);

            // The frozen Wire contract rejects a player snapshot without a
            // private view (ValidatePrivatePlayerView). The minimal test
            // channel therefore models the actual authorization-loss boundary
            // as a closed confirmed state on the same binding; the real
            // session path is exercised by the spectator rebind and room/epoch
            // probes. The Wire rejection itself remains pinned below.
            Envelope invalidPrivate = CreatePlayerBaselineEnvelope(
                stateVersion: 5,
                eventSeq: 105);
            invalidPrivate.SyncResponse.Player.PrivateView = null;
            Assert.Throws<WireMalformedException>(() => WireCodec.Encode(invalidPrivate),
                "player private revocation is not representable on the frozen player wire");

            var revoked = new SessionViewState(
                1,
                TableConnectionState.Closed,
                _session!.Binding,
                _session.PlayerSnapshot!.Clone(),
                null,
                null,
                null,
                "PRIVATE_REVOKED",
                false,
                null);
            _presenter!.OnSessionViewChanged(this, revoked);

            Assert.IsFalse(_presenter.LatestView!.Identity.IsPrivateAuthorized,
                "private revocation must reach the presenter");
            Assert.IsNull(_presenter.LatestView.Own);
            Assert.AreEqual(0, _presenter.AnimationQueue.PendingCount);
            typeof(TablePresenter).GetMethod("UpdateAnimationBanner", BindingFlags.NonPublic | BindingFlags.Instance)!.Invoke(_presenter, null);
            Assert.IsFalse(banner.gameObject.activeSelf);
        }

        [UnityTest]
        public IEnumerator B2bFormalProbe14_RoomConnectionOwnerRebindMustClearPrivateQueue()
        {
            yield return LoadAndBindTableSceneAsync();
            _presenter!.enabled = false;

            PlayerSnapshot draw = _session!.PlayerSnapshot!.Clone();
            draw.StateVersion = 2;
            draw.EventSeq = 102;
            draw.Cursor = new Mahjong.Contracts.Wire.StreamCursor { StreamVersion = 1, ProjectionSeq = 2 };
            draw.PrivateView.DrawnTileId = 27;
            _channel!.EnqueueEnvelope(B2bTypedPush(
                draw,
                1,
                2,
                false,
                B2bEvent(102, 0, WireEventType.TileDrawn, EventVisibility.Private, 2,
                    e => e.TileDrawn = new TileDrawn { TurnNumber = 2, Player = 0, TileId = 27, WallRemaining = 67 })));
            yield return PumpAndDispatch();
            Assert.AreEqual(1, _presenter.AnimationQueue.PendingCount);

            PlayerSnapshot reboundPlayer = CreatePlayerBaselineEnvelope(
                sessionId: "session_table_1",
                roomId: "room_next",
                stateVersion: 5,
                eventSeq: 105).SyncResponse.Player;
            yield return ReconnectBinding(
                "room_next",
                Role.Player,
                0,
                3,
                7,
                9,
                reboundPlayer);

            Assert.AreEqual("room_next", _presenter.LatestView!.Identity.RoomId);
            Assert.AreEqual(3UL, _presenter.LatestView.Identity.BindingEpoch);
            Assert.AreEqual(7UL, _presenter.LatestView.Identity.ConnectionEpoch);
            Assert.AreEqual(9UL, _presenter.LatestView.Identity.OwnerEpoch);
            Assert.AreEqual(0, _presenter.AnimationQueue.PendingCount, "room/epoch rebind must clear the old private queue");
            typeof(TablePresenter).GetMethod("UpdateAnimationBanner", BindingFlags.NonPublic | BindingFlags.Instance)!.Invoke(_presenter, null);
            Assert.IsFalse(FormalField<TextMeshProUGUI>("_animationBannerText").gameObject.activeSelf);
        }

        [UnityTest]
        public IEnumerator B2bFormalProbe15_RoundResetMustClearPrivateQueueAndKeepNewAction()
        {
            yield return LoadAndBindTableSceneAsync();
            _presenter!.enabled = false;

            PlayerSnapshot draw = _session!.PlayerSnapshot!.Clone();
            draw.StateVersion = 2;
            draw.EventSeq = 102;
            draw.Cursor = new Mahjong.Contracts.Wire.StreamCursor { StreamVersion = 1, ProjectionSeq = 2 };
            draw.PrivateView.DrawnTileId = 27;
            _channel!.EnqueueEnvelope(B2bTypedPush(
                draw,
                1,
                2,
                false,
                B2bEvent(102, 0, WireEventType.TileDrawn, EventVisibility.Private, 2,
                    e => e.TileDrawn = new TileDrawn { TurnNumber = 2, Player = 0, TileId = 27, WallRemaining = 67 })));
            yield return PumpAndDispatch();
            Assert.AreEqual(1, _presenter.AnimationQueue.PendingCount);

            PlayerSnapshot nextRound = CreatePlayerPushEnvelope(
                stateVersion: 3,
                eventSeq: 103,
                projectionSeq: 3,
                isFullSnapshot: true).PlayerUpdate.Snapshot;
            nextRound.RoundId = "round_next";
            nextRound.PublicView.Board.RoundNumber = 2;
            _channel.EnqueueEnvelope(B2bTypedPush(nextRound, 0, 3, true));
            yield return PumpAndDispatch();

            Assert.AreEqual("round_next", _presenter.LatestView!.Identity.RoundId);
            Assert.AreEqual(0, _presenter.AnimationQueue.PendingCount);
            typeof(TablePresenter).GetMethod("UpdateAnimationBanner", BindingFlags.NonPublic | BindingFlags.Instance)!.Invoke(_presenter, null);
            var banner = FormalField<TextMeshProUGUI>("_animationBannerText");
            Assert.IsFalse(banner.gameObject.activeSelf);

            yield return SendTypedDiscard(4, 104, 3, 4, 45);
            Assert.IsTrue(_presenter.LastVisibleEventMapping!.Accepted, _presenter.LastVisibleEventMapping.Code);
            Assert.AreEqual(1, _presenter.AnimationQueue.PendingCount);
        }

        [UnityTest]
        public IEnumerator B2bFormalProbe16_LegacyEmptyBatchKeepsDifferenceFallback()
        {
            yield return LoadAndBindTableSceneAsync();
            _presenter!.enabled = false;

            PlayerSnapshot next = _session!.PlayerSnapshot!.Clone();
            next.StateVersion = 3;
            next.EventSeq = 103;
            next.Cursor = new Mahjong.Contracts.Wire.StreamCursor { StreamVersion = 1, ProjectionSeq = 3 };
            next.PublicView.Board.Players[1].Discards.Add(new DiscardView
            {
                TileId = 44,
                TurnNumber = 3,
                Tsumogiri = false
            });

            var legacyView = new SessionViewState(
                1,
                TableConnectionState.Ready,
                _session.Binding,
                next,
                null,
                null,
                null,
                null,
                false,
                new StreamCursor(new StreamVersion(next.Cursor.StreamVersion), new ProjectionSeq(next.Cursor.ProjectionSeq)));
            _presenter.OnSessionViewChanged(this, legacyView);

            Assert.IsNull(_presenter.LastVisibleEventMapping);
            Assert.AreEqual(1, _presenter.AnimationQueue.PendingCount,
                "Kind=None legacy batch must retain the confirmed difference fallback");
            Assert.IsTrue(_presenter.AnimationQueue.TryDequeue(out TableAnimationItem? item));
            Assert.AreEqual(TableAnimationKind.Discard, item!.Kind);
        }

        [UnityTest]
        public IEnumerator B2bFormalProbe17_DuplicateRollbackSparseStateOnlyAndEmptyDeltaMatrix()
        {
            yield return LoadAndBindTableSceneAsync();
            _presenter!.enabled = false;

            yield return SendTypedDiscard(2, 102, 1, 2, 44);
            Assert.AreEqual(1, _presenter.AnimationQueue.PendingCount);

            // Replaying the exact accepted frame must not create a second item.
            PlayerSnapshot duplicate = _session!.PlayerSnapshot!.Clone();
            duplicate.StateVersion = 2;
            duplicate.EventSeq = 102;
            duplicate.Cursor = new Mahjong.Contracts.Wire.StreamCursor { StreamVersion = 1, ProjectionSeq = 2 };
            _channel!.EnqueueEnvelope(B2bTypedPush(
                duplicate,
                1,
                2,
                false,
                B2bEvent(102, 0, WireEventType.TileDiscarded, EventVisibility.Public, 2,
                    e => e.TileDiscarded = new TileDiscarded { TurnNumber = 2, Player = 1, TileId = 44 })));
            yield return PumpAndDispatch();
            Assert.AreEqual(1, _presenter.AnimationQueue.PendingCount, "duplicate frame must not replay");

            // A rollback frame is ignored by the real Client and cannot enqueue.
            PlayerSnapshot rollback = CreatePlayerPushEnvelope(
                stateVersion: 2,
                eventSeq: 101,
                projectionSeq: 1).PlayerUpdate.Snapshot;
            _channel.EnqueueEnvelope(B2bTypedPush(rollback, 0, 1, false));
            yield return PumpAndDispatch();
            Assert.AreEqual(1, _presenter.AnimationQueue.PendingCount, "rollback frame must not replay");

            // A sparse event seq above the watermark is legal.
            yield return SendTypedDiscard(3, 108, 2, 3, 45);
            Assert.IsTrue(_presenter.LastVisibleEventMapping!.Accepted, _presenter.LastVisibleEventMapping.Code);
            Assert.AreEqual(2, _presenter.AnimationQueue.PendingCount, "sparse event is one new animation");

            // Legal state-only event: state fact, no fabricated animation.
            PlayerSnapshot stateOnly = _session.PlayerSnapshot!.Clone();
            stateOnly.StateVersion = 4;
            stateOnly.EventSeq = 109;
            stateOnly.Cursor = new Mahjong.Contracts.Wire.StreamCursor { StreamVersion = 1, ProjectionSeq = 4 };
            _channel.EnqueueEnvelope(B2bTypedPush(
                stateOnly,
                3,
                4,
                false,
                B2bEvent(109, 0, WireEventType.StackingStarted, EventVisibility.Public, 4,
                    e => e.StackingStarted = new StackingStarted { TurnNumber = 4 })));
            yield return PumpAndDispatch();
            Assert.IsTrue(_presenter.LastVisibleEventMapping!.Accepted, _presenter.LastVisibleEventMapping.Code);
            Assert.AreEqual(1, _presenter.LastVisibleEventMapping.StateOnlyEvents.Count);
            Assert.AreEqual(2, _presenter.AnimationQueue.PendingCount, "state-only must not fabricate an animation");

            // A legal incremental with no events at all also advances without animation.
            PlayerSnapshot emptyDelta = _session.PlayerSnapshot!.Clone();
            emptyDelta.StateVersion = 5;
            emptyDelta.EventSeq = 109;
            emptyDelta.Cursor = new Mahjong.Contracts.Wire.StreamCursor { StreamVersion = 1, ProjectionSeq = 5 };
            _channel.EnqueueEnvelope(B2bTypedPush(emptyDelta, 4, 5, false));
            yield return PumpAndDispatch();
            Assert.IsTrue(_presenter.LastVisibleEventMapping!.Accepted, _presenter.LastVisibleEventMapping.Code);
            Assert.AreEqual(0, _presenter.LastVisibleEventMapping.AnimatedEvents.Count);
            Assert.AreEqual(2, _presenter.AnimationQueue.PendingCount, "empty delta must not animate");
        }

        [UnityTest]
        public IEnumerator B2bFormalProbe21_PendingCaptureThenSpectatorRebindMustDropOldBatch()
        {
            yield return LoadAndBindTableSceneAsync();
            _presenter!.enabled = false;

            SessionCoordinator seed = _coordinator!;
            var gate = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            int captures = 0;
            var delayed = new SessionCoordinator(
                _session,
                _queue,
                _channel,
                _dispatcher!,
                new AppConfig(),
                1,
                async () =>
                {
                    if (Interlocked.Increment(ref captures) == 1)
                    {
                        await gate.Task;
                    }

                    return await _queue!.CaptureAsync(CancellationToken.None);
                });
            _coordinator = delayed;
            _presenter.Bind(delayed, _mockNav, delayed, () => _mockNav!.OpenSettlement());
            delayed.Publish(1, seed.Current);
            for (int i = 0; i < 20; i++)
            {
                _dispatcher!.Update();
                yield return null;
            }

            Assert.IsTrue(_presenter.LatestView!.Identity.IsPrivateAuthorized);

            PlayerSnapshot old = _session!.PlayerSnapshot!.Clone();
            old.StateVersion = 2;
            old.EventSeq = 102;
            old.Cursor = new Mahjong.Contracts.Wire.StreamCursor { StreamVersion = 1, ProjectionSeq = 2 };
            old.PrivateView.DrawnTileId = 27;
            _channel!.EnqueueEnvelope(B2bTypedPush(
                old,
                1,
                2,
                false,
                B2bEvent(102, 0, WireEventType.TileDrawn, EventVisibility.Private, 2,
                    e => e.TileDrawn = new TileDrawn { TurnNumber = 2, Player = 0, TileId = 27, WallRemaining = 67 })));
            var pump = _session.PumpOnceAsync(CancellationToken.None);
            while (!pump.IsCompleted) yield return null;
            for (int i = 0; i < 30 && Volatile.Read(ref captures) == 0; i++) yield return null;
            Assert.GreaterOrEqual(Volatile.Read(ref captures), 1);
            Assert.AreEqual(1UL, _coordinator.Current.PlayerSnapshot!.StateVersion);

            yield return ReconnectBinding("room_table_1", Role.Spectator, -1, 2, 2, 2, null);
            Assert.AreEqual(PlayerTableRole.Spectator, _presenter.LatestView!.Identity.Role);
            Assert.AreEqual(0, _presenter.AnimationQueue.PendingCount);

            gate.SetResult(true);
            for (int i = 0; i < 50; i++)
            {
                _dispatcher!.Update();
                yield return null;
            }

            Assert.AreEqual(PlayerTableRole.Spectator, _presenter.LatestView!.Identity.Role);
            Assert.AreEqual(0, _presenter.AnimationQueue.PendingCount,
                "old player batch must not be rebased onto the spectator binding");
            Assert.IsNull(_presenter.LastVisibleEventMapping);
            var banner = FormalField<TextMeshProUGUI>("_animationBannerText");
            typeof(TablePresenter).GetMethod("UpdateAnimationBanner", BindingFlags.NonPublic | BindingFlags.Instance)!.Invoke(_presenter, null);
            Assert.IsFalse(banner.gameObject.activeSelf);
        }

        [UnityTest]
        public IEnumerator B2bFormalProbe22_PendingCaptureThenRoomEpochRebindMustDropOldBatchAndKeepNewAction()
        {
            yield return LoadAndBindTableSceneAsync();
            _presenter!.enabled = false;

            SessionCoordinator seed = _coordinator!;
            var gate = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            int captures = 0;
            var delayed = new SessionCoordinator(
                _session,
                _queue,
                _channel,
                _dispatcher!,
                new AppConfig(),
                1,
                async () =>
                {
                    if (Interlocked.Increment(ref captures) == 1)
                    {
                        await gate.Task;
                    }

                    return await _queue!.CaptureAsync(CancellationToken.None);
                });
            _coordinator = delayed;
            _presenter.Bind(delayed, _mockNav, delayed, () => _mockNav!.OpenSettlement());
            delayed.Publish(1, seed.Current);
            for (int i = 0; i < 20; i++)
            {
                _dispatcher!.Update();
                yield return null;
            }

            PlayerSnapshot old = _session!.PlayerSnapshot!.Clone();
            old.StateVersion = 2;
            old.EventSeq = 102;
            old.Cursor = new Mahjong.Contracts.Wire.StreamCursor { StreamVersion = 1, ProjectionSeq = 2 };
            old.PrivateView.DrawnTileId = 27;
            _channel!.EnqueueEnvelope(B2bTypedPush(
                old,
                1,
                2,
                false,
                B2bEvent(102, 0, WireEventType.TileDrawn, EventVisibility.Private, 2,
                    e => e.TileDrawn = new TileDrawn { TurnNumber = 2, Player = 0, TileId = 27, WallRemaining = 67 })));
            var pump = _session.PumpOnceAsync(CancellationToken.None);
            while (!pump.IsCompleted) yield return null;
            for (int i = 0; i < 30 && Volatile.Read(ref captures) == 0; i++) yield return null;
            Assert.GreaterOrEqual(Volatile.Read(ref captures), 1);

            PlayerSnapshot reboundPlayer = CreatePlayerBaselineEnvelope(
                sessionId: "session_table_1",
                roomId: "room_next",
                stateVersion: 5,
                eventSeq: 105).SyncResponse.Player;
            yield return ReconnectBinding("room_next", Role.Player, 0, 3, 7, 9, reboundPlayer);
            gate.SetResult(true);
            for (int i = 0; i < 50; i++)
            {
                _dispatcher!.Update();
                yield return null;
            }

            Assert.AreEqual("room_next", _presenter.LatestView!.Identity.RoomId);
            Assert.AreEqual(3UL, _presenter.LatestView.Identity.BindingEpoch);
            Assert.AreEqual(7UL, _presenter.LatestView.Identity.ConnectionEpoch);
            Assert.AreEqual(9UL, _presenter.LatestView.Identity.OwnerEpoch);
            Assert.AreEqual(0, _presenter.AnimationQueue.PendingCount);

            PlayerSnapshot fresh = _session.PlayerSnapshot!.Clone();
            fresh.StateVersion = 6;
            fresh.EventSeq = 106;
            fresh.Cursor = new Mahjong.Contracts.Wire.StreamCursor { StreamVersion = 1, ProjectionSeq = 2 };
            fresh.PublicView.Board.Players[1].Discards.Add(new DiscardView
            {
                TileId = 45,
                TurnNumber = 6,
                Tsumogiri = false
            });
            Envelope freshPush = B2bTypedPush(
                fresh,
                1,
                2,
                false,
                B2bEvent(106, 0, WireEventType.TileDiscarded, EventVisibility.Public, 6,
                    e => e.TileDiscarded = new TileDiscarded { TurnNumber = 6, Player = 1, TileId = 45 }));
            freshPush.BindingEpoch = 3;
            freshPush.RoomId = "room_next";
            _channel.EnqueueEnvelope(freshPush);
            yield return PumpAndDispatch();

            Assert.IsTrue(_presenter.LastVisibleEventMapping!.Accepted, _presenter.LastVisibleEventMapping.Code);
            Assert.AreEqual(1, _presenter.AnimationQueue.PendingCount, "new authorized action after the rebind must play once");
        }

        [UnityTest]
        public IEnumerator B2bFormalProbe23_NewCoordinatorSameSessionMustNotInheritOldAcceptanceFence()
        {
            yield return LoadAndBindTableSceneAsync();
            _presenter!.enabled = false;

            yield return SendTypedDiscard(2, 102, 1, 2, 44);
            Assert.AreEqual(2L, _coordinator!.AcceptedSequence, "old coordinator acceptance watermark");

            var replacement = new SessionCoordinator(
                _session,
                _queue,
                _channel,
                _dispatcher!,
                new AppConfig(),
                generation: 2);
            _coordinator = replacement;
            _presenter.Bind(replacement, _mockNav, replacement, () => _mockNav!.OpenSettlement());

            PlayerSnapshot baseline = _session!.PlayerSnapshot!.Clone();
            baseline.StateVersion = 3;
            baseline.EventSeq = 103;
            baseline.Cursor = new Mahjong.Contracts.Wire.StreamCursor { StreamVersion = 1, ProjectionSeq = 3 };
            _channel!.EnqueueEnvelope(B2bTypedPush(baseline, 2, 3, true));
            yield return PumpAndDispatch();
            Assert.AreEqual(3UL, _presenter.LatestView!.Identity.StateVersion);
            Assert.AreEqual(0, _presenter.AnimationQueue.PendingCount);
            Assert.AreEqual(1L, replacement.AcceptedSequence, "new coordinator counter starts in its own domain");

            yield return SendTypedDiscard(4, 104, 3, 4, 45);
            Assert.AreEqual(2L, replacement.AcceptedSequence);
            Assert.IsTrue(_presenter.LastVisibleEventMapping!.Accepted, _presenter.LastVisibleEventMapping.Code);
            Assert.AreEqual(1, _presenter.AnimationQueue.PendingCount,
                "a new action from a new coordinator counter domain must not inherit the old fence");

            typeof(TablePresenter).GetMethod("UpdateAnimationBanner", BindingFlags.NonPublic | BindingFlags.Instance)!.Invoke(_presenter, null);
            var banner = FormalField<TextMeshProUGUI>("_animationBannerText");
            Assert.IsTrue(banner.gameObject.activeSelf);
            Assert.IsNotEmpty(banner.text);
        }

        [UnityTest]
        public IEnumerator B2bFormalProbe24_PublishedUndispatchedSpectatorRebindMustClearOldBatch()
        {
            yield return LoadAndBindTableSceneAsync();
            _presenter!.enabled = false;
            SessionCoordinator seed = _coordinator!;
            var gate = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            int captures = 0;
            var delayed = new SessionCoordinator(
                _session, _queue, _channel, _dispatcher!, new AppConfig(), 1,
                async () =>
                {
                    if (Interlocked.Increment(ref captures) == 1) await gate.Task;
                    return await _queue!.CaptureAsync(CancellationToken.None);
                });
            _coordinator = delayed;
            _presenter.Bind(delayed, _mockNav, delayed, () => _mockNav!.OpenSettlement());
            delayed.Publish(1, seed.Current);
            for (int i = 0; i < 20; i++) { _dispatcher!.Update(); yield return null; }

            PlayerSnapshot old = _session!.PlayerSnapshot!.Clone();
            old.StateVersion = 2;
            old.EventSeq = 102;
            old.Cursor = new Mahjong.Contracts.Wire.StreamCursor { StreamVersion = 1, ProjectionSeq = 2 };
            old.PrivateView.DrawnTileId = 27;
            _channel!.EnqueueEnvelope(B2bTypedPush(
                old, 1, 2, false,
                B2bEvent(102, 0, WireEventType.TileDrawn, EventVisibility.Private, 2,
                    e => e.TileDrawn = new TileDrawn { TurnNumber = 2, Player = 0, TileId = 27, WallRemaining = 67 })));
            var pump = _session.PumpOnceAsync(CancellationToken.None);
            while (!pump.IsCompleted) yield return null;
            for (int i = 0; i < 30 && Volatile.Read(ref captures) == 0; i++) yield return null;

            gate.SetResult(true);
            for (int i = 0; i < 50; i++)
            {
                if (_coordinator.Current.PlayerSnapshot?.StateVersion >= 2) break;
                yield return null;
            }

            Assert.AreEqual(2UL, _coordinator.Current.PlayerSnapshot!.StateVersion,
                "old capture is published but still undispatched");
            yield return ReconnectBinding("room_table_1", Role.Spectator, -1, 2, 2, 2, null, dispatch: false);
            for (int i = 0; i < 60; i++) { _dispatcher!.Update(); yield return null; }

            Assert.AreEqual(PlayerTableRole.Spectator, _presenter.LatestView!.Identity.Role);
            Assert.AreEqual(0, _presenter.AnimationQueue.PendingCount,
                "published-but-undispatched old batch must be cleared by the spectator boundary");
            Assert.IsNull(_presenter.LastVisibleEventMapping);
            typeof(TablePresenter).GetMethod("UpdateAnimationBanner", BindingFlags.NonPublic | BindingFlags.Instance)!.Invoke(_presenter, null);
            Assert.IsFalse(FormalField<TextMeshProUGUI>("_animationBannerText").gameObject.activeSelf);
        }

        [UnityTest]
        public IEnumerator B2bFormalProbe25_PublishedUndispatchedRoomEpochRebindMustKeepNewAction()
        {
            yield return LoadAndBindTableSceneAsync();
            _presenter!.enabled = false;
            SessionCoordinator seed = _coordinator!;
            var gate = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            int captures = 0;
            var delayed = new SessionCoordinator(
                _session, _queue, _channel, _dispatcher!, new AppConfig(), 1,
                async () =>
                {
                    if (Interlocked.Increment(ref captures) == 1) await gate.Task;
                    return await _queue!.CaptureAsync(CancellationToken.None);
                });
            _coordinator = delayed;
            _presenter.Bind(delayed, _mockNav, delayed, () => _mockNav!.OpenSettlement());
            delayed.Publish(1, seed.Current);
            for (int i = 0; i < 20; i++) { _dispatcher!.Update(); yield return null; }

            PlayerSnapshot old = _session!.PlayerSnapshot!.Clone();
            old.StateVersion = 2;
            old.EventSeq = 102;
            old.Cursor = new Mahjong.Contracts.Wire.StreamCursor { StreamVersion = 1, ProjectionSeq = 2 };
            old.PrivateView.DrawnTileId = 27;
            _channel!.EnqueueEnvelope(B2bTypedPush(
                old, 1, 2, false,
                B2bEvent(102, 0, WireEventType.TileDrawn, EventVisibility.Private, 2,
                    e => e.TileDrawn = new TileDrawn { TurnNumber = 2, Player = 0, TileId = 27, WallRemaining = 67 })));
            var pump = _session.PumpOnceAsync(CancellationToken.None);
            while (!pump.IsCompleted) yield return null;
            for (int i = 0; i < 30 && Volatile.Read(ref captures) == 0; i++) yield return null;

            gate.SetResult(true);
            for (int i = 0; i < 50; i++)
            {
                if (_coordinator.Current.PlayerSnapshot?.StateVersion >= 2) break;
                yield return null;
            }

            PlayerSnapshot rebound = CreatePlayerBaselineEnvelope(
                sessionId: "session_table_1",
                roomId: "room_next",
                stateVersion: 5,
                eventSeq: 105).SyncResponse.Player;
            yield return ReconnectBinding("room_next", Role.Player, 0, 3, 7, 9, rebound, dispatch: false);
            for (int i = 0; i < 60; i++) { _dispatcher!.Update(); yield return null; }

            Assert.AreEqual("room_next", _presenter.LatestView!.Identity.RoomId);
            Assert.AreEqual(3UL, _presenter.LatestView.Identity.BindingEpoch);
            Assert.AreEqual(0, _presenter.AnimationQueue.PendingCount,
                "published-but-undispatched old batch must be cleared by the room/epoch boundary");

            PlayerSnapshot fresh = _session.PlayerSnapshot!.Clone();
            fresh.StateVersion = 6;
            fresh.EventSeq = 106;
            fresh.Cursor = new Mahjong.Contracts.Wire.StreamCursor { StreamVersion = 1, ProjectionSeq = 2 };
            fresh.PublicView.Board.Players[1].Discards.Add(new DiscardView { TileId = 45, TurnNumber = 6, Tsumogiri = false });
            Envelope freshPush = B2bTypedPush(
                fresh, 1, 2, false,
                B2bEvent(106, 0, WireEventType.TileDiscarded, EventVisibility.Public, 6,
                    e => e.TileDiscarded = new TileDiscarded { TurnNumber = 6, Player = 1, TileId = 45 }));
            freshPush.BindingEpoch = 3;
            freshPush.RoomId = "room_next";
            _channel.EnqueueEnvelope(freshPush);
            yield return PumpAndDispatch();

            Assert.IsTrue(_presenter.LastVisibleEventMapping!.Accepted, _presenter.LastVisibleEventMapping.Code);
            Assert.AreEqual(1, _presenter.AnimationQueue.PendingCount, "new action after room/epoch rebind must play once");
        }

        [UnityTest]
        public IEnumerator B2bFormalProbe26_PrivateRevokeViaCoordinatorPublishMustClearRenderer()
        {
            yield return LoadAndBindTableSceneAsync();
            _presenter!.enabled = false;

            PlayerSnapshot draw = _session!.PlayerSnapshot!.Clone();
            draw.StateVersion = 2;
            draw.EventSeq = 102;
            draw.Cursor = new Mahjong.Contracts.Wire.StreamCursor { StreamVersion = 1, ProjectionSeq = 2 };
            draw.PrivateView.DrawnTileId = 27;
            _channel!.EnqueueEnvelope(B2bTypedPush(
                draw, 1, 2, false,
                B2bEvent(102, 0, WireEventType.TileDrawn, EventVisibility.Private, 2,
                    e => e.TileDrawn = new TileDrawn { TurnNumber = 2, Player = 0, TileId = 27, WallRemaining = 67 })));
            yield return PumpAndDispatch();
            Assert.AreEqual(1, _presenter.AnimationQueue.PendingCount);
            typeof(TablePresenter).GetMethod("UpdateAnimationBanner", BindingFlags.NonPublic | BindingFlags.Instance)!.Invoke(_presenter, null);
            var banner = FormalField<TextMeshProUGUI>("_animationBannerText");
            Assert.IsTrue(banner.gameObject.activeSelf);

            var revoked = new SessionViewState(
                1,
                TableConnectionState.Closed,
                _session.Binding,
                _session.PlayerSnapshot!.Clone(),
                null,
                null,
                null,
                "PRIVATE_REVOKED",
                false,
                null);
            _coordinator!.Publish(1, revoked);
            for (int i = 0; i < 30; i++) { _dispatcher!.Update(); yield return null; }

            Assert.IsFalse(_presenter.LatestView!.Identity.IsPrivateAuthorized);
            Assert.IsNull(_presenter.LatestView.Own);
            Assert.AreEqual(0, _presenter.AnimationQueue.PendingCount);
            typeof(TablePresenter).GetMethod("UpdateAnimationBanner", BindingFlags.NonPublic | BindingFlags.Instance)!.Invoke(_presenter, null);
            Assert.IsFalse(banner.gameObject.activeSelf);
        }

        [UnityTest]
        public IEnumerator B2bFormalProbe27_ControlledDispatcherMustNeverShowSupersededPrivateFrame()
        {
            yield return LoadAndBindTableSceneAsync();
            _presenter!.enabled = false;
            SessionCoordinator seed = _coordinator!;

            var controlled = new MainThreadDispatcher(64);
            var coordinator = new SessionCoordinator(
                _session,
                _queue,
                _channel,
                controlled,
                new AppConfig(),
                generation: 1);
            _coordinator = coordinator;
            _presenter.Bind(coordinator, _mockNav, coordinator, () => _mockNav!.OpenSettlement());
            coordinator.Publish(1, seed.Current);
            for (int i = 0; i < 10 && _presenter.LatestView == null; i++)
            {
                controlled.Update(1, 1000f);
                yield return null;
            }

            Assert.IsNotNull(_presenter.LatestView);
            Assert.IsTrue(_presenter.LatestView!.Identity.IsPrivateAuthorized);

            PlayerSnapshot old = _session!.PlayerSnapshot!.Clone();
            old.StateVersion = 2;
            old.EventSeq = 102;
            old.Cursor = new Mahjong.Contracts.Wire.StreamCursor { StreamVersion = 1, ProjectionSeq = 2 };
            old.PrivateView.DrawnTileId = 27;
            _channel!.EnqueueEnvelope(B2bTypedPush(
                old, 1, 2, false,
                B2bEvent(102, 0, WireEventType.TileDrawn, EventVisibility.Private, 2,
                    e => e.TileDrawn = new TileDrawn { TurnNumber = 2, Player = 0, TileId = 27, WallRemaining = 67 })));
            var pump = _session.PumpOnceAsync(CancellationToken.None);
            while (!pump.IsCompleted) yield return null;
            for (int i = 0; i < 30 && coordinator.Current.PlayerSnapshot?.StateVersion < 2; i++)
            {
                yield return null;
            }

            Assert.AreEqual(2UL, coordinator.Current.PlayerSnapshot!.StateVersion);
            Assert.GreaterOrEqual(controlled.PendingCount, 1,
                "old private publication must still be queued when the spectator binding is accepted");

            yield return ReconnectBinding("room_table_1", Role.Spectator, -1, 2, 2, 2, null, dispatch: false);
            Assert.AreEqual((int)Mahjong.Contracts.ProtocolRole.Spectator, coordinator.Current.Binding!.Role);
            Assert.GreaterOrEqual(controlled.PendingCount, 2,
                "the old private publication and new spectator baseline must both be pending");

            var banner = FormalField<TextMeshProUGUI>("_animationBannerText");
            int guard = 0;
            while (controlled.PendingCount > 0 && guard++ < 30)
            {
                controlled.Update(1, 1000f);
                Assert.AreEqual(0, _presenter.AnimationQueue.PendingCount,
                    "a superseded private publication must never enter the animation queue");
                typeof(TablePresenter).GetMethod("UpdateAnimationBanner", BindingFlags.NonPublic | BindingFlags.Instance)!.Invoke(_presenter, null);
                Assert.IsFalse(banner.gameObject.activeSelf,
                    "a superseded private publication must never display its tile");
                yield return null;
            }

            Assert.AreEqual(PlayerTableRole.Spectator, _presenter.LatestView!.Identity.Role);
            Assert.AreEqual(0, _presenter.AnimationQueue.PendingCount);
            Assert.IsNull(_presenter.LastVisibleEventMapping);
        }

        [UnityTest]
        public IEnumerator B2bFormalProbe28_AcceptedSpectatorPendingCaptureMustFenceOldPrivatePublication()
        {
            yield return LoadAndBindTableSceneAsync();
            _presenter!.enabled = false;
            SessionCoordinator seed = _coordinator!;

            var controlled = new MainThreadDispatcher(64);
            var gate = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            int captures = 0;
            var coordinator = new SessionCoordinator(
                _session, _queue, _channel, controlled, new AppConfig(), 1,
                async () =>
                {
                    if (Interlocked.Increment(ref captures) == 2) await gate.Task;
                    return await _queue!.CaptureAsync(CancellationToken.None);
                });
            _coordinator = coordinator;
            _presenter.Bind(coordinator, _mockNav, coordinator, () => _mockNav!.OpenSettlement());
            coordinator.Publish(1, seed.Current);
            for (int i = 0; i < 10 && _presenter.LatestView == null; i++) { controlled.Update(1, 1000f); yield return null; }

            PlayerSnapshot old = _session!.PlayerSnapshot!.Clone();
            old.StateVersion = 2;
            old.EventSeq = 102;
            old.Cursor = new Mahjong.Contracts.Wire.StreamCursor { StreamVersion = 1, ProjectionSeq = 2 };
            old.PrivateView.DrawnTileId = 27;
            _channel!.EnqueueEnvelope(B2bTypedPush(
                old, 1, 2, false,
                B2bEvent(102, 0, WireEventType.TileDrawn, EventVisibility.Private, 2,
                    e => e.TileDrawn = new TileDrawn { TurnNumber = 2, Player = 0, TileId = 27, WallRemaining = 67 })));
            var pump = _session.PumpOnceAsync(CancellationToken.None);
            while (!pump.IsCompleted) yield return null;
            for (int i = 0; i < 30 && coordinator.Current.PlayerSnapshot?.StateVersion < 2; i++) yield return null;
            Assert.AreEqual(2UL, coordinator.Current.PlayerSnapshot!.StateVersion);
            Assert.GreaterOrEqual(controlled.PendingCount, 1);

            yield return ReconnectBinding("room_table_1", Role.Spectator, -1, 2, 2, 2, null, dispatch: false);
            Assert.AreEqual((int)Mahjong.Contracts.ProtocolRole.Spectator, coordinator.AcceptedAuthority!.Role);
            Assert.AreEqual((int)Mahjong.Contracts.ProtocolRole.Player, coordinator.Current.Binding!.Role,
                "the new spectator capture is still pending");
            Assert.GreaterOrEqual(Volatile.Read(ref captures), 2);

            var banner = FormalField<TextMeshProUGUI>("_animationBannerText");
            controlled.Update(1, 1000f);
            Assert.AreEqual(0, _presenter.AnimationQueue.PendingCount,
                "an accepted-but-pending spectator identity must fence the old private publication");
            typeof(TablePresenter).GetMethod("UpdateAnimationBanner", BindingFlags.NonPublic | BindingFlags.Instance)!.Invoke(_presenter, null);
            Assert.IsFalse(banner.gameObject.activeSelf);

            gate.SetResult(true);
            for (int i = 0; i < 40; i++) { controlled.Update(1, 1000f); yield return null; }
            Assert.AreEqual(PlayerTableRole.Spectator, _presenter.LatestView!.Identity.Role);
            Assert.AreEqual(0, _presenter.AnimationQueue.PendingCount);
        }

        [UnityTest]
        public IEnumerator B2bFormalProbe29_PublishedAcceptanceOfPrivateRevocationMustFenceOldPublication()
        {
            yield return LoadAndBindTableSceneAsync();
            _presenter!.enabled = false;
            SessionCoordinator seed = _coordinator!;
            var controlled = new MainThreadDispatcher(64);
            var coordinator = new SessionCoordinator(
                _session, _queue, _channel, controlled, new AppConfig(), 1);
            _coordinator = coordinator;
            _presenter.Bind(coordinator, _mockNav, coordinator, () => _mockNav!.OpenSettlement());
            coordinator.Publish(1, seed.Current);
            for (int i = 0; i < 10 && _presenter.LatestView == null; i++) { controlled.Update(1, 1000f); yield return null; }

            PlayerSnapshot old = _session!.PlayerSnapshot!.Clone();
            old.StateVersion = 2;
            old.EventSeq = 102;
            old.Cursor = new Mahjong.Contracts.Wire.StreamCursor { StreamVersion = 1, ProjectionSeq = 2 };
            old.PrivateView.DrawnTileId = 27;
            _channel!.EnqueueEnvelope(B2bTypedPush(
                old, 1, 2, false,
                B2bEvent(102, 0, WireEventType.TileDrawn, EventVisibility.Private, 2,
                    e => e.TileDrawn = new TileDrawn { TurnNumber = 2, Player = 0, TileId = 27, WallRemaining = 67 })));
            var pump = _session.PumpOnceAsync(CancellationToken.None);
            while (!pump.IsCompleted) yield return null;
            for (int i = 0; i < 30 && coordinator.Current.PlayerSnapshot?.StateVersion < 2; i++) yield return null;
            Assert.GreaterOrEqual(controlled.PendingCount, 1);

            PlayerSnapshot revokedSnapshot = _session.PlayerSnapshot!.Clone();
            revokedSnapshot.StateVersion = 3;
            revokedSnapshot.EventSeq = 103;
            revokedSnapshot.Cursor = new Mahjong.Contracts.Wire.StreamCursor { StreamVersion = 1, ProjectionSeq = 3 };
            revokedSnapshot.PrivateView = null;
            var revoked = new SessionViewState(
                1,
                TableConnectionState.Ready,
                _session.Binding,
                revokedSnapshot,
                null,
                null,
                null,
                "PRIVATE_REVOKED",
                false,
                null,
                null,
                coordinator.AcceptedAuthority!.AcceptanceSequence + 1);
            coordinator.Publish(1, revoked);
            Assert.IsFalse(SessionAuthority.FromView(coordinator.Current).IsPrivateAuthorized);

            var banner = FormalField<TextMeshProUGUI>("_animationBannerText");
            controlled.Update(1, 1000f);
            Assert.AreEqual(0, _presenter.AnimationQueue.PendingCount,
                "published private revocation must fence the older private publication");
            typeof(TablePresenter).GetMethod("UpdateAnimationBanner", BindingFlags.NonPublic | BindingFlags.Instance)!.Invoke(_presenter, null);
            Assert.IsFalse(banner.gameObject.activeSelf);
        }

        [UnityTest]
        public IEnumerator B2bFormalProbe30_AppliedOldAnimationMustBeClearedWhenPrivateRevocationPublishes()
        {
            yield return LoadAndBindTableSceneAsync();
            _presenter!.enabled = false;
            SessionCoordinator seed = _coordinator!;
            var controlled = new MainThreadDispatcher(64);
            var coordinator = new SessionCoordinator(
                _session, _queue, _channel, controlled, new AppConfig(), 1);
            _coordinator = coordinator;
            _presenter.Bind(coordinator, _mockNav, coordinator, () => _mockNav!.OpenSettlement());
            coordinator.Publish(1, seed.Current);
            for (int i = 0; i < 10 && _presenter.LatestView == null; i++) { controlled.Update(1, 1000f); yield return null; }

            PlayerSnapshot old = _session!.PlayerSnapshot!.Clone();
            old.StateVersion = 2;
            old.EventSeq = 102;
            old.Cursor = new Mahjong.Contracts.Wire.StreamCursor { StreamVersion = 1, ProjectionSeq = 2 };
            old.PrivateView.DrawnTileId = 27;
            _channel!.EnqueueEnvelope(B2bTypedPush(
                old, 1, 2, false,
                B2bEvent(102, 0, WireEventType.TileDrawn, EventVisibility.Private, 2,
                    e => e.TileDrawn = new TileDrawn { TurnNumber = 2, Player = 0, TileId = 27, WallRemaining = 67 })));
            var pump = _session.PumpOnceAsync(CancellationToken.None);
            while (!pump.IsCompleted) yield return null;
            for (int i = 0; i < 30 && coordinator.Current.PlayerSnapshot?.StateVersion < 2; i++) yield return null;
            controlled.Update(1, 1000f);
            Assert.AreEqual(1, _presenter.AnimationQueue.PendingCount,
                "old private animation is applied but not yet displayed");

            PlayerSnapshot revokedSnapshot = _session.PlayerSnapshot!.Clone();
            revokedSnapshot.StateVersion = 3;
            revokedSnapshot.EventSeq = 103;
            revokedSnapshot.Cursor = new Mahjong.Contracts.Wire.StreamCursor { StreamVersion = 1, ProjectionSeq = 3 };
            revokedSnapshot.PrivateView = null;
            var revoked = new SessionViewState(
                1,
                TableConnectionState.Ready,
                _session.Binding,
                revokedSnapshot,
                null,
                null,
                null,
                "PRIVATE_REVOKED",
                false,
                null,
                null,
                coordinator.AcceptedAuthority!.AcceptanceSequence + 1);
            coordinator.Publish(1, revoked);

            var banner = FormalField<TextMeshProUGUI>("_animationBannerText");
            typeof(TablePresenter).GetMethod("UpdateAnimationBanner", BindingFlags.NonPublic | BindingFlags.Instance)!.Invoke(_presenter, null);
            Assert.AreEqual(0, _presenter.AnimationQueue.PendingCount,
                "display boundary must clear an already-applied animation after private revocation");
            Assert.IsFalse(banner.gameObject.activeSelf);
        }

        [UnityTest]
        public IEnumerator B2bFormalProbe31_LateCaptureMustNotRollbackAcceptedPrivateRevocation()
        {
            yield return LoadAndBindTableSceneAsync();
            _presenter!.enabled = false;
            SessionCoordinator seed = _coordinator!;
            var controlled = new MainThreadDispatcher(64);
            var gate = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            int captures = 0;
            var coordinator = new SessionCoordinator(
                _session, _queue, _channel, controlled, new AppConfig(), 1,
                async () =>
                {
                    if (Interlocked.Increment(ref captures) == 1) await gate.Task;
                    return await _queue!.CaptureAsync(CancellationToken.None);
                });
            _coordinator = coordinator;
            _presenter.Bind(coordinator, _mockNav, coordinator, () => _mockNav!.OpenSettlement());
            coordinator.Publish(1, seed.Current);
            for (int i = 0; i < 10; i++) { controlled.Update(1, 1000f); yield return null; }

            PlayerSnapshot old = _session!.PlayerSnapshot!.Clone();
            old.StateVersion = 2;
            old.EventSeq = 102;
            old.Cursor = new Mahjong.Contracts.Wire.StreamCursor { StreamVersion = 1, ProjectionSeq = 2 };
            old.PrivateView.DrawnTileId = 27;
            _channel!.EnqueueEnvelope(B2bTypedPush(
                old, 1, 2, false,
                B2bEvent(102, 0, WireEventType.TileDrawn, EventVisibility.Private, 2,
                    e => e.TileDrawn = new TileDrawn { TurnNumber = 2, Player = 0, TileId = 27, WallRemaining = 67 })));
            var pump = _session.PumpOnceAsync(CancellationToken.None);
            while (!pump.IsCompleted) yield return null;
            for (int i = 0; i < 30 && Volatile.Read(ref captures) == 0; i++) yield return null;
            Assert.GreaterOrEqual(Volatile.Read(ref captures), 1);

            PlayerSnapshot revokedSnapshot = _session.PlayerSnapshot!.Clone();
            revokedSnapshot.StateVersion = 3;
            revokedSnapshot.EventSeq = 103;
            revokedSnapshot.Cursor = new Mahjong.Contracts.Wire.StreamCursor { StreamVersion = 1, ProjectionSeq = 3 };
            revokedSnapshot.PrivateView = null;
            long revokedSeq = coordinator.AcceptedAuthority!.AcceptanceSequence + 1;
            coordinator.Publish(1, new SessionViewState(
                1, TableConnectionState.Ready, _session.Binding, revokedSnapshot, null, null, null,
                "PRIVATE_REVOKED", false, null, null, revokedSeq));
            Assert.IsFalse(coordinator.AcceptedAuthority!.IsPrivateAuthorized);

            gate.SetResult(true);
            for (int i = 0; i < 40; i++) { controlled.Update(1, 1000f); yield return null; }
            Assert.IsFalse(coordinator.AcceptedAuthority!.IsPrivateAuthorized,
                "late old capture must not roll authority back");
            Assert.AreEqual(revokedSeq, coordinator.AcceptedAuthority.AcceptanceSequence);
            Assert.AreEqual(0, _presenter.AnimationQueue.PendingCount);
            typeof(TablePresenter).GetMethod("UpdateAnimationBanner", BindingFlags.NonPublic | BindingFlags.Instance)!.Invoke(_presenter, null);
            Assert.IsFalse(FormalField<TextMeshProUGUI>("_animationBannerText").gameObject.activeSelf);
        }

        [UnityTest]
        public IEnumerator B2bFormalProbe32_LateCaptureMustNotUnfenceAppliedPrivateAnimation()
        {
            yield return LoadAndBindTableSceneAsync();
            _presenter!.enabled = false;
            SessionCoordinator seed = _coordinator!;
            var controlled = new MainThreadDispatcher(64);
            var gate = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            int captures = 0;
            var coordinator = new SessionCoordinator(
                _session, _queue, _channel, controlled, new AppConfig(), 1,
                async () =>
                {
                    if (Interlocked.Increment(ref captures) == 2) await gate.Task;
                    return await _queue!.CaptureAsync(CancellationToken.None);
                });
            _coordinator = coordinator;
            _presenter.Bind(coordinator, _mockNav, coordinator, () => _mockNav!.OpenSettlement());
            coordinator.Publish(1, seed.Current);
            for (int i = 0; i < 10; i++) { controlled.Update(1, 1000f); yield return null; }

            PlayerSnapshot old = _session!.PlayerSnapshot!.Clone();
            old.StateVersion = 2;
            old.EventSeq = 102;
            old.Cursor = new Mahjong.Contracts.Wire.StreamCursor { StreamVersion = 1, ProjectionSeq = 2 };
            old.PrivateView.DrawnTileId = 27;
            _channel!.EnqueueEnvelope(B2bTypedPush(
                old, 1, 2, false,
                B2bEvent(102, 0, WireEventType.TileDrawn, EventVisibility.Private, 2,
                    e => e.TileDrawn = new TileDrawn { TurnNumber = 2, Player = 0, TileId = 27, WallRemaining = 67 })));
            var pump = _session.PumpOnceAsync(CancellationToken.None);
            while (!pump.IsCompleted) yield return null;
            for (int i = 0; i < 20; i++) { controlled.Update(1, 1000f); yield return null; }
            Assert.AreEqual(1, _presenter.AnimationQueue.PendingCount);

            PlayerSnapshot emptyDelta = _session.PlayerSnapshot!.Clone();
            emptyDelta.StateVersion = 3;
            emptyDelta.EventSeq = 103;
            emptyDelta.Cursor = new Mahjong.Contracts.Wire.StreamCursor { StreamVersion = 1, ProjectionSeq = 3 };
            _channel.EnqueueEnvelope(B2bTypedPush(emptyDelta, 2, 3, false));
            var deltaPump = _session.PumpOnceAsync(CancellationToken.None);
            while (!deltaPump.IsCompleted) yield return null;
            for (int i = 0; i < 30 && Volatile.Read(ref captures) < 2; i++) yield return null;

            PlayerSnapshot revokedSnapshot = _session.PlayerSnapshot!.Clone();
            revokedSnapshot.StateVersion = 4;
            revokedSnapshot.EventSeq = 104;
            revokedSnapshot.Cursor = new Mahjong.Contracts.Wire.StreamCursor { StreamVersion = 1, ProjectionSeq = 4 };
            revokedSnapshot.PrivateView = null;
            long revokedSeq = coordinator.AcceptedAuthority!.AcceptanceSequence + 1;
            coordinator.Publish(1, new SessionViewState(
                1, TableConnectionState.Ready, _session.Binding, revokedSnapshot, null, null, null,
                "PRIVATE_REVOKED", false, null, null, revokedSeq));

            gate.SetResult(true);
            for (int i = 0; i < 20; i++) { controlled.Update(1, 1000f); yield return null; }
            Assert.IsFalse(coordinator.AcceptedAuthority!.IsPrivateAuthorized);
            Assert.AreEqual(revokedSeq, coordinator.AcceptedAuthority.AcceptanceSequence);
            typeof(TablePresenter).GetMethod("UpdateAnimationBanner", BindingFlags.NonPublic | BindingFlags.Instance)!.Invoke(_presenter, null);
            Assert.AreEqual(0, _presenter.AnimationQueue.PendingCount);
            Assert.IsFalse(FormalField<TextMeshProUGUI>("_animationBannerText").gameObject.activeSelf);
        }

        [UnityTest]
        public IEnumerator B2bFormalProbe33_NewerAcceptedRoundPendingCaptureMustFenceLateOldCapture()
        {
            yield return LoadAndBindTableSceneAsync();
            _presenter!.enabled = false;
            SessionCoordinator seed = _coordinator!;
            var controlled = new MainThreadDispatcher(64);
            var oldGate = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            var newGate = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            int captures = 0;
            var coordinator = new SessionCoordinator(
                _session, _queue, _channel, controlled, new AppConfig(), 1,
                async () =>
                {
                    int call = Interlocked.Increment(ref captures);
                    if (call == 1) await oldGate.Task;
                    else if (call == 2) await newGate.Task;
                    return await _queue!.CaptureAsync(CancellationToken.None);
                });
            _coordinator = coordinator;
            _presenter.Bind(coordinator, _mockNav, coordinator, () => _mockNav!.OpenSettlement());
            coordinator.Publish(1, seed.Current);
            for (int i = 0; i < 10; i++) { controlled.Update(1, 1000f); yield return null; }

            PlayerSnapshot old = _session!.PlayerSnapshot!.Clone();
            old.StateVersion = 2;
            old.EventSeq = 102;
            old.Cursor = new Mahjong.Contracts.Wire.StreamCursor { StreamVersion = 1, ProjectionSeq = 2 };
            old.PrivateView.DrawnTileId = 27;
            _channel!.EnqueueEnvelope(B2bTypedPush(
                old, 1, 2, false,
                B2bEvent(102, 0, WireEventType.TileDrawn, EventVisibility.Private, 2,
                    e => e.TileDrawn = new TileDrawn { TurnNumber = 2, Player = 0, TileId = 27, WallRemaining = 67 })));
            var oldPump = _session.PumpOnceAsync(CancellationToken.None);
            while (!oldPump.IsCompleted) yield return null;

            PlayerSnapshot nextRound = CreatePlayerPushEnvelope(
                stateVersion: 3,
                eventSeq: 103,
                projectionSeq: 3,
                isFullSnapshot: true).PlayerUpdate.Snapshot;
            nextRound.RoundId = "round_2";
            nextRound.PublicView.Board.RoundNumber = 2;
            _channel.EnqueueEnvelope(B2bTypedPush(nextRound, 0, 3, true));
            var newPump = _session.PumpOnceAsync(CancellationToken.None);
            while (!newPump.IsCompleted) yield return null;
            for (int i = 0; i < 40 && Volatile.Read(ref captures) < 2; i++) yield return null;

            Assert.AreEqual(TableConnectionState.Ready, _session.State);
            Assert.AreEqual("round_2", _session.PlayerSnapshot!.RoundId);
            Assert.AreEqual("round_2", coordinator.AcceptedAuthority!.RoundId);
            Assert.AreEqual(2, Volatile.Read(ref captures));
            Assert.AreEqual(1UL, coordinator.Current.PlayerSnapshot!.StateVersion,
                "both captures are pending, Current remains the old baseline");

            oldGate.SetResult(true);
            for (int i = 0; i < 20; i++) { controlled.Update(1, 1000f); yield return null; }
            Assert.AreEqual("round_2", coordinator.AcceptedAuthority!.RoundId);
            Assert.AreEqual(3L, coordinator.AcceptedAuthority.AcceptanceSequence,
                "late old capture must not replace the newer accepted round");
            Assert.AreEqual(0, _presenter.AnimationQueue.PendingCount);
            typeof(TablePresenter).GetMethod("UpdateAnimationBanner", BindingFlags.NonPublic | BindingFlags.Instance)!.Invoke(_presenter, null);
            Assert.IsFalse(FormalField<TextMeshProUGUI>("_animationBannerText").gameObject.activeSelf);

            newGate.SetResult(true);
            for (int i = 0; i < 40; i++) { controlled.Update(1, 1000f); yield return null; }
            Assert.AreEqual("round_2", _presenter.LatestView!.Identity.RoundId);

            PlayerSnapshot fresh = _session.PlayerSnapshot!.Clone();
            fresh.StateVersion = 4;
            fresh.EventSeq = 104;
            fresh.Cursor = new Mahjong.Contracts.Wire.StreamCursor { StreamVersion = 1, ProjectionSeq = 4 };
            fresh.PublicView.Board.Players[1].Discards.Add(new DiscardView { TileId = 45, TurnNumber = 4, Tsumogiri = false });
            _channel.EnqueueEnvelope(B2bTypedPush(
                fresh, 3, 4, false,
                B2bEvent(104, 0, WireEventType.TileDiscarded, EventVisibility.Public, 4,
                    e => e.TileDiscarded = new TileDiscarded { TurnNumber = 4, Player = 1, TileId = 45 })));
            var freshPump = _session.PumpOnceAsync(CancellationToken.None);
            while (!freshPump.IsCompleted) yield return null;
            for (int i = 0; i < 40; i++) { controlled.Update(1, 1000f); yield return null; }
            Assert.AreEqual(1, _presenter.AnimationQueue.PendingCount,
                "new round action after both captures must play exactly once");
        }

        [UnityTest]
        public IEnumerator B2bFormalProbe34_ReverseRolePendingCapture()
        {
            yield return RunReverseRoleScenario(holdCapture: true);
        }

        [UnityTest]
        public IEnumerator B2bFormalProbe35_ReverseRolePublishedUndispatched()
        {
            yield return RunReverseRoleScenario(holdCapture: false);
        }

        private IEnumerator RunReverseRoleScenario(bool holdCapture)
        {
            yield return LoadAndBindTableSceneAsync();
            _presenter!.enabled = false;

            Assert.AreEqual(1UL, _session!.PlayerSnapshot!.StateVersion);
            Assert.AreEqual(101UL, _session.PlayerSnapshot.EventSeq);

            yield return ReconnectBinding("room_table_1", Role.Spectator, -1, 2, 2, 2, null);
            Assert.AreEqual(TableConnectionState.Ready, _session!.State);
            Assert.IsNotNull(_session.PublicSnapshot);
            Assert.AreEqual(Mahjong.Contracts.ProtocolRole.Spectator, _session.Binding!.Role);
            Assert.AreEqual(1UL, _session.PlayerSnapshot!.StateVersion, "inactive player cache stays at its original coordinates");
            Assert.AreEqual(101UL, _session.PlayerSnapshot.EventSeq);
            Assert.AreEqual(2UL, _session.PublicSnapshot!.StateVersion);
            Assert.AreEqual(102UL, _session.PublicSnapshot.EventSeq);
            Assert.AreEqual((int)Mahjong.Contracts.ProtocolRole.Spectator, _coordinator!.Current.Binding!.Role);
            Assert.AreEqual(2UL, _coordinator.Current.Binding.BindingEpoch);
            Assert.AreEqual(2UL, _coordinator.Current.PublicSnapshot!.StateVersion);
            Assert.AreEqual(102UL, _coordinator.Current.PublicSnapshot.EventSeq);
            Assert.AreEqual(PlayerTableRole.Spectator, _presenter.LatestView!.Identity.Role);
            Assert.AreEqual(2UL, _presenter.LatestView.Identity.StateVersion);
            Assert.AreEqual(102UL, _presenter.LatestView.Identity.EventSeq);
            Assert.IsFalse(_presenter.LatestView.Identity.IsPrivateAuthorized);

            SessionCoordinator seed = _coordinator!;
            var controlled = new MainThreadDispatcher(64);
            var gate = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            int captures = 0;
            var coordinator = new SessionCoordinator(
                _session, _queue, _channel, controlled, new AppConfig(), 1,
                async () =>
                {
                    int call = Interlocked.Increment(ref captures);
                    if (call == 1 && holdCapture) await gate.Task;
                    return await _queue!.CaptureAsync(CancellationToken.None);
                });
            _coordinator = coordinator;
            _presenter.Bind(coordinator, _mockNav, coordinator);
            coordinator.Publish(1, seed.Current);
            for (int i = 0; i < 20; i++) { controlled.Update(1, 1000f); yield return null; }
            Assert.AreEqual(PlayerTableRole.Spectator, _presenter.LatestView!.Identity.Role);
            Assert.IsNull(_presenter.LatestView.Own);

            Envelope oldPush = PlayModeScriptedTableChannel.CreatePublicPush(
                "session_table_1", "room_table_1", 2, 67, 3, 3, 103);
            oldPush.PublicUpdate.Snapshot.View.Board.Players[1].Discards.Add(
                new DiscardView { TileId = 44, TurnNumber = 3, Tsumogiri = false });
            oldPush.PublicUpdate.VisibleEvents.Add(new PublicEventEnvelope
            {
                EventSchemaVersion = ProtocolConstants.EventSchemaVersion,
                EventSeq = 103,
                EventOrdinal = 0,
                CommandVersion = 3,
                EventType = WireEventType.TileDiscarded,
                Visibility = EventVisibility.Public,
                TileDiscarded = new TileDiscarded { TurnNumber = 3, Player = 1, TileId = 44 }
            });
            _channel!.EnqueueEnvelope(oldPush);
            var oldPump = _session.PumpOnceAsync(CancellationToken.None);
            while (!oldPump.IsCompleted) yield return null;
            Assert.IsFalse(oldPump.IsFaulted, oldPump.Exception?.ToString());
            for (int i = 0; i < 40 && Volatile.Read(ref captures) < 1; i++) yield return null;
            Assert.AreEqual(1, Volatile.Read(ref captures));
            if (holdCapture)
            {
                Assert.AreEqual(2UL, coordinator.Current.PublicSnapshot!.StateVersion);
                Assert.AreEqual(0, controlled.PendingCount);
            }
            else
            {
                for (int i = 0; i < 40 && coordinator.Current.PublicSnapshot?.StateVersion != 3; i++) yield return null;
                Assert.AreEqual(3UL, coordinator.Current.PublicSnapshot!.StateVersion);
                Assert.GreaterOrEqual(controlled.PendingCount, 1);
            }

            yield return ReconnectBinding("room_table_1", Role.Player, 0, 3, 3, 3, null, dispatch: false);
            Assert.AreEqual(TableConnectionState.Ready, _session.State);
            Assert.IsNotNull(_session.PlayerSnapshot!.PrivateView);
            for (int i = 0; i < 40 && coordinator.Current.Binding?.Role != (int)Mahjong.Contracts.ProtocolRole.Player; i++) yield return null;
            Assert.AreEqual((int)Mahjong.Contracts.ProtocolRole.Player, coordinator.AcceptedAuthority!.Role);
            Assert.IsTrue(coordinator.AcceptedAuthority.IsPrivateAuthorized);
            Assert.AreEqual((int)Mahjong.Contracts.ProtocolRole.Player, coordinator.Current.Binding!.Role);
            Assert.GreaterOrEqual(controlled.PendingCount, holdCapture ? 1 : 2);
            gate.TrySetResult(true);
            var banner = FormalField<TextMeshProUGUI>("_animationBannerText");
            for (int i = 0; i < 40; i++)
            {
                controlled.Update(1, 1000f);
                Assert.AreEqual(0, _presenter.AnimationQueue.PendingCount,
                    "old spectator callback must not animate after player acceptance");
                typeof(TablePresenter).GetMethod("UpdateAnimationBanner", BindingFlags.NonPublic | BindingFlags.Instance)!.Invoke(_presenter, null);
                Assert.IsFalse(banner.gameObject.activeSelf);
                yield return null;
            }
            Assert.AreEqual(PlayerTableRole.Player, _presenter.LatestView!.Identity.Role);
            Assert.IsTrue(_presenter.LatestView.Identity.IsPrivateAuthorized);

            PlayerSnapshot fresh = _session.PlayerSnapshot.Clone();
            fresh.StateVersion = 6;
            fresh.EventSeq = 106;
            fresh.Cursor = new Mahjong.Contracts.Wire.StreamCursor { StreamVersion = 1, ProjectionSeq = 2 };
            fresh.PrivateView.DrawnTileId = 31;
            Envelope freshPush = B2bTypedPush(fresh, 1, 2, false,
                B2bEvent(106, 0, WireEventType.TileDrawn, EventVisibility.Private, 6,
                    e => e.TileDrawn = new TileDrawn { TurnNumber = 6, Player = 0, TileId = 31, WallRemaining = 67 }));
            freshPush.BindingEpoch = 3;
            _channel.EnqueueEnvelope(freshPush);
            var freshPump = _session.PumpOnceAsync(CancellationToken.None);
            while (!freshPump.IsCompleted) yield return null;
            Assert.IsFalse(freshPump.IsFaulted, freshPump.Exception?.ToString());
            for (int i = 0; i < 40; i++) { controlled.Update(1, 1000f); yield return null; }
            Assert.IsTrue(_presenter.LastVisibleEventMapping!.Accepted, _presenter.LastVisibleEventMapping.Code);
            Assert.AreEqual(1, _presenter.AnimationQueue.PendingCount,
                "newly authorized private draw must animate once");
            typeof(TablePresenter).GetMethod("UpdateAnimationBanner", BindingFlags.NonPublic | BindingFlags.Instance)!.Invoke(_presenter, null);
            Assert.IsTrue(banner.gameObject.activeSelf);
            Assert.IsNotEmpty(banner.text);
            Assert.AreEqual(0, _presenter.AnimationQueue.PendingCount);
            _channel.EnqueueEnvelope(freshPush);
            var duplicatePump = _session.PumpOnceAsync(CancellationToken.None);
            while (!duplicatePump.IsCompleted) yield return null;
            for (int i = 0; i < 20; i++) { controlled.Update(1, 1000f); yield return null; }
            Assert.AreEqual(0, _presenter.AnimationQueue.PendingCount,
                "duplicate private frame must not requeue");
        }

        [UnityTest]
        public IEnumerator B2bFormalProbe06_DelayedCaptureWithNewBindingMustNotRebaseOldBatch()
        {
            yield return LoadAndBindTableSceneAsync();
            _presenter!.enabled = false;

            var gate = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            int captures = 0;
            var delayedCoordinator = new SessionCoordinator(
                _session,
                _queue,
                _channel,
                _dispatcher!,
                new AppConfig(),
                1,
                async () =>
                {
                    int call = Interlocked.Increment(ref captures);
                    if (call == 1)
                    {
                        await gate.Task;
                    }

                    return await _queue!.CaptureAsync(CancellationToken.None);
                });
            _coordinator = delayedCoordinator;
            _presenter.Bind(delayedCoordinator, _mockNav, delayedCoordinator, () => _mockNav!.OpenSettlement());

            PlayerSnapshot oldSnapshot = _session!.PlayerSnapshot!.Clone();
            oldSnapshot.StateVersion = 2;
            oldSnapshot.EventSeq = 102;
            oldSnapshot.Cursor = new Mahjong.Contracts.Wire.StreamCursor { StreamVersion = 1, ProjectionSeq = 2 };
            oldSnapshot.PublicView.Board.Players[1].Discards.Add(new DiscardView
            {
                TileId = 44,
                TurnNumber = 2,
                Tsumogiri = false
            });
            _channel!.EnqueueEnvelope(B2bTypedPush(
                oldSnapshot,
                1,
                2,
                false,
                B2bEvent(102, 0, WireEventType.TileDiscarded, EventVisibility.Public, 2,
                    e => e.TileDiscarded = new TileDiscarded { TurnNumber = 2, Player = 1, TileId = 44 })));

            var oldPump = _session.PumpOnceAsync(CancellationToken.None);
            while (!oldPump.IsCompleted) yield return null;

            for (int i = 0; i < 30 && Volatile.Read(ref captures) == 0; i++)
            {
                yield return null;
            }

            Assert.GreaterOrEqual(Volatile.Read(ref captures), 1, "the old snapshot must be captured before the rebind");
            Assert.AreEqual(0, _presenter.AnimationQueue.PendingCount,
                "old event must not be dispatched before the capture gate releases");

            // The old accepted snapshot is held inside CaptureAsync. A new
            // binding/room epoch arrives before that capture completes.
            var disconnect = _session.DisconnectAsync(CancellationToken.None);
            while (!disconnect.IsCompleted) yield return null;
            var reopen = _session.OpenAsync(
                new TableSessionOpenRequest("ticket_1", "client_1"),
                CancellationToken.None);
            while (!reopen.IsCompleted) yield return null;

            _channel.EnqueueEnvelope(PlayModeScriptedTableChannel.CreateWelcome(
                "session_table_1",
                "room_table_1",
                Role.Player,
                0,
                bindingEpoch: 2));
            var welcomePump = _session.PumpOnceAsync(CancellationToken.None);
            while (!welcomePump.IsCompleted) yield return null;

            string? syncCorrelation = _channel.SentEnvelopes[_channel.SentEnvelopes.Count - 1].CorrelationId;
            Envelope reboundSync = CreatePlayerBaselineEnvelope(
                stateVersion: 5,
                eventSeq: 105,
                correlationId: syncCorrelation);
            reboundSync.BindingEpoch = 2;
            reboundSync.SyncResponse.Player.Cursor = new Mahjong.Contracts.Wire.StreamCursor
            {
                StreamVersion = 1,
                ProjectionSeq = 2
            };
            _channel.EnqueueEnvelope(reboundSync);
            var syncPump = _session.PumpOnceAsync(CancellationToken.None);
            while (!syncPump.IsCompleted) yield return null;
            Assert.AreEqual(TableConnectionState.Ready, _session.State);
            Assert.AreEqual(2UL, _session.Binding!.BindingEpoch.Value);

            gate.SetResult(true);
            for (int i = 0; i < 50; i++)
            {
                _dispatcher!.Update();
                yield return null;
            }

            Assert.IsNotNull(_presenter.LatestView, "the new binding baseline must still reach the scene");
            Assert.AreEqual(2UL, _presenter.LatestView!.Identity.BindingEpoch);
            Assert.AreEqual(0, _presenter.AnimationQueue.PendingCount,
                "old typed batch must be dropped rather than rebased onto the new binding; rejected=" +
                _presenter.AnimationQueue.LastRejection);
            Assert.IsNull(_presenter.LastVisibleEventMapping);
            typeof(TablePresenter).GetMethod("UpdateAnimationBanner", BindingFlags.NonPublic | BindingFlags.Instance)!.Invoke(_presenter, null);
            var banner = FormalField<TextMeshProUGUI>("_animationBannerText");
            Assert.IsFalse(banner.gameObject.activeSelf);
        }

        private sealed class FormalSessionSnapshotView : ISessionView
        {
            public FormalSessionSnapshotView(SessionViewState current) { Current = current; }
            public SessionViewState Current { get; }
            public event EventHandler<SessionViewState>? Changed { add { } remove { } }
        }

        private static ProtocolCommand TestCommand()
        {
            var payload = CommandPayloadFactory.SubmitAction(
                "round_1",
                "dec_1",
                1UL,
                ProtocolActionType.DiscardTile,
                "opt_1",
                null);
            return new ProtocolCommand(
                CommandKind.SubmitAction,
                payload,
                new RequestId("test_req"),
                new RequestScopeId("test_scope"),
                new StateVersion(1));
        }

        private int GetUnresolvedOutboxCount()
        {
            return _outbox!.LoadUnresolvedAsync(CancellationToken.None).GetAwaiter().GetResult().Count;
        }

        private class MockNavigation : IAppNavigation
        {
            public bool LobbyOpened { get; private set; }
            public bool BackToMenuCalled { get; private set; }
            public bool QuitRequested { get; private set; }
            public bool SettlementOpened { get; private set; }

            public void OpenLobby() => LobbyOpened = true;
            public void BackToMenu() => BackToMenuCalled = true;
            public void RequestQuit() => QuitRequested = true;
            public void OpenSettlement() => SettlementOpened = true;
            public bool IsLocalGameStartAvailable => false;
            public System.Threading.Tasks.Task<LocalGameStartResult> StartLocalGameAsync() =>
                System.Threading.Tasks.Task.FromResult(LocalGameStartResult.Failed(LocalGameStartResult.LocalHostUnavailableCode));
        }

        private sealed class RecordingAutoSettlementNavigation : MockNavigation, ILocalLiteMatchNavigation
        {
            public int AutomaticOpens { get; private set; }
            public string? OpenedRoundId { get; private set; }
            public LocalLiteMatchProgress? CurrentMatchProgress => null;

            public bool TryOpenLocalMatchSettlement(string roundId)
            {
                AutomaticOpens++;
                OpenedRoundId = roundId;
                return true;
            }

            public Task<LocalGameStartResult> StartPreparedLocalMatchAsync(Mahjong.Domain.MatchLength length,
                string characterId, ILocalLiteOpeningPreparation preparation, Mahjong.Domain.Cheat.SeatCharacters? characters = null) => throw new NotSupportedException();
            public Task<LocalGameStartResult> ContinuePreparedLocalMatchAsync(ILocalLiteOpeningPreparation preparation) =>
                throw new NotSupportedException();
        }
    }
}
