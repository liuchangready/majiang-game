#nullable enable
using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using NUnit.Framework;
using UnityEngine;
using UnityEngine.EventSystems;
using UnityEngine.TestTools;
using Mahjong.Client;
using Mahjong.Domain;
using Mahjong.Domain.Stacking;
using Mahjong.LocalHost;
using Mahjong.Contracts.Wire;
using ProtocolConstants = Mahjong.Contracts.ProtocolConstants;
using Mahjong.Unity.App;
using Mahjong.Unity.Spectator;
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

namespace Mahjong.Unity.Tests.PlayMode
{
    public sealed class SettlementPlayModeTests
    {
        private sealed class FixedSessionView : ISessionView
        {
            public FixedSessionView(SessionViewState current) => Current = current;
            public SessionViewState Current { get; }
            public event EventHandler<SessionViewState>? Changed { add { } remove { } }
        }

        [SetUp]
        public void SetUp()
        {
            UiThemeProvider.EnsureLineBreakingRules();
        }

        private IEnumerator LoadSceneAsync(AppRoot root, SceneId sceneId)
        {
            var task = root.Router.LoadAsync(sceneId);
            while (!task.IsCompleted)
            {
                yield return null;
            }
            Assert.IsTrue(task.Result, $"Failed to load scene {sceneId}");
            yield return null;
            Canvas.ForceUpdateCanvases();
        }

        private TableSessionBinding CreateBinding(string sessionId, string roomId = "room_tsumo", ProtocolRole role = ProtocolRole.Spectator, int seat = -1,
            ulong ownerEpoch = 1, ulong bindingEpoch = 1, ulong connectionEpoch = 1)
        {
            return new TableSessionBinding(
                new SessionId(sessionId),
                new RoomId(roomId),
                "table_1",
                role,
                seat,
                new ConnectionEpoch(connectionEpoch),
                new OwnerEpoch(ownerEpoch),
                new BindingEpoch(bindingEpoch),
                new RequestScope(new RequestScopeId("scope_1"), "account_1", role, new RoomId(roomId), 1000, 2000),
                new StreamBaseline(new StateVersion(1), new EventSeq(1), new StreamCursor(new StreamVersion(1), new ProjectionSeq(1))));
        }

        private SessionViewState CreateLiteState(long generation, string sessionId, PublicSnapshot snapshot,
            ulong ownerEpoch = 1, ulong bindingEpoch = 1, ulong connectionEpoch = 1)
        {
            var player = new PlayerSnapshot { SessionId = sessionId, RoundId = snapshot.RoundId,
                PrivateView = new PlayerPrivateView { Seat = 0, Control = new PlayerControlView { ControlEpoch = 1 } } };
            return new SessionViewState(generation, TableConnectionState.Ready,
                CreateBinding(sessionId, role: ProtocolRole.Player, seat: 0, ownerEpoch: ownerEpoch,
                    bindingEpoch: bindingEpoch, connectionEpoch: connectionEpoch), player, snapshot, null, null, null);
        }

        private static async Task<SessionViewState> CaptureRealExhaustiveState(string saveDirectory)
        {
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(120));
            CancellationToken ct = timeout.Token;
            const string roundId = "unity-real-exhaustive";
            int[] tenpai = { 0, 1, 2, 8, 9, 10, 72, 73, 74, 52, 53, 54, 36 };
            var spec = new RoundSpec(roundId, 0, 1, 0, 0, new long[] { 25000, 25000, 25000, 25000 }, 0);
            TileId[] order = Enumerable.Range(0, TileId.Count).Select(id => new TileId(id)).ToArray();
            var layout = TilePositionMap.CreateDealt(RecordedRandomDraw.Create("unity-real-layout", order), 0);
            int[] slots = layout.TilesInZone(TileZone.Hand, 0).Take(13).Select(tile => Array.IndexOf(order, tile)).ToArray();
            for (int i = 0; i < tenpai.Length; i++)
            {
                int from = Array.IndexOf(order, new TileId(tenpai[i]));
                (order[from], order[slots[i]]) = (order[slots[i]], order[from]);
            }
            var initial = RoundStateMachine.CreateDealt(spec,
                TilePositionMap.CreateDealt(RecordedRandomDraw.Create("unity-real-draw", order), 0));
            var options = new LocalTableHostOptions { SaveDirectory = saveDirectory, RoomId = "unity-real-draw-room",
                OwnerInstanceId = Guid.NewGuid().ToString("N"), SeatPlan = LocalTableSeatPlan.AllFourHumanSeats };
            typeof(LocalTableHostOptions).GetProperty("InitialRound", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!
                .SetValue(options, initial);
            var room = await LocalTableHost.OpenRoomAsync(options, ct);
            var sessions = new TableSession[4];
            var pumps = new Task[4];
            using var pumpCancellation = CancellationTokenSource.CreateLinkedTokenSource(ct);
            try
            {
                for (int seat = 0; seat < 4; seat++)
                {
                    var ticket = room.CreatePlayerTicket(seat);
                    var channel = await room.ConnectAsync(ticket, ct);
                    var session = new TableSession(channel, new InMemoryOutboxStore());
                    sessions[seat] = session;
                    await session.OpenAsync(new TableSessionOpenRequest(ticket.Value, "unity-draw-seat-" + seat), ct);
                    pumps[seat] = Task.Run(async () =>
                    {
                        try { while (!pumpCancellation.IsCancellationRequested) await session.PumpOnceAsync(pumpCancellation.Token); }
                        catch (OperationCanceledException) { }
                    }, ct);
                }
                var applied = new HashSet<string>();
                var tried = new HashSet<string>();
                int requests = 0;
                while (sessions[0].PlayerSnapshot?.PublicView?.Board?.Phase != GamePhase.RoundEnd)
                {
                    ct.ThrowIfCancellationRequested();
                    bool submitted = false;
                    for (int seat = 0; seat < 4; seat++)
                    {
                        var session = sessions[seat];
                        Assert.AreNotEqual(TableConnectionState.Faulted, session.State, session.LastError);
                        var current = session.PlayerSnapshot;
                        var decision = current?.PrivateView?.Decision;
                        if (decision == null || applied.Contains(seat + ":" + decision.DecisionId)) continue;
                        string attempt = seat + ":" + decision.DecisionId + ":" + current!.StateVersion;
                        if (!tried.Add(attempt)) continue;
                        var action = decision.Actions.FirstOrDefault(item => item.ActionType == (uint)Mahjong.Contracts.ProtocolActionType.Pass)
                            ?? decision.Actions.FirstOrDefault(item => item.ActionType == (uint)Mahjong.Contracts.ProtocolActionType.DiscardTile &&
                                (!current.PrivateView.HasDrawnTileId || item.TileIds.Contains(current.PrivateView.DrawnTileId)))
                            ?? decision.Actions.FirstOrDefault(item => item.ActionType == (uint)Mahjong.Contracts.ProtocolActionType.DiscardTile);
                        if (action == null) continue;
                        var actionType = (Mahjong.Contracts.ProtocolActionType)action.ActionType;
                        uint[] tiles = actionType == Mahjong.Contracts.ProtocolActionType.DiscardTile && current.PrivateView.HasDrawnTileId && action.TileIds.Contains(current.PrivateView.DrawnTileId)
                            ? new[] { current.PrivateView.DrawnTileId } : action.TileIds.ToArray();
                        string request = "unity-real-draw-" + ++requests;
                        var resolved = new TaskCompletionSource<TableReceiptResolvedEventArgs>(TaskCreationOptions.RunContinuationsAsynchronously);
                        EventHandler<TableReceiptResolvedEventArgs> handler = (_, args) =>
                        {
                            if (args.Command.Key.RequestId.Value == request) resolved.TrySetResult(args);
                        };
                        session.ReceiptResolved += handler;
                        try
                        {
                            var payload = Mahjong.Contracts.CommandPayloadFactory.SubmitAction(current.RoundId, decision.DecisionId,
                                decision.ControlEpoch, actionType, optionId: action.OptionId, tileIds: tiles);
                            var command = new Mahjong.Contracts.ProtocolCommand(Mahjong.Contracts.CommandKind.SubmitAction, payload,
                                new Mahjong.Contracts.RequestId(request), session.Binding!.Scope.ScopeId, new StateVersion(current.StateVersion),
                                new Mahjong.Contracts.RoundId(current.RoundId), new Mahjong.Contracts.DecisionId(decision.DecisionId),
                                new Mahjong.Contracts.ControlEpoch(decision.ControlEpoch));
                            Assert.IsTrue((await session.SubmitAsync(command, ct)).Sent);
                            Task completed = await Task.WhenAny(resolved.Task, Task.Delay(5000, ct));
                            Assert.AreSame(resolved.Task, completed, "The real host must resolve each request.");
                            var receipt = await resolved.Task;
                            if (receipt.Resolution.ReceiptStatus == Mahjong.Contracts.ReceiptStatus.Applied)
                                applied.Add(seat + ":" + decision.DecisionId);
                            else Assert.AreEqual("STALE_STATE_VERSION", receipt.Resolution.ReasonCode);
                        }
                        finally { session.ReceiptResolved -= handler; }
                        submitted = true;
                        break;
                    }
                    if (!submitted) await Task.Delay(5, ct);
                }
                var player = sessions[0].PlayerSnapshot!;
                Assert.AreEqual("EXHAUSTIVE_DRAW", player.PublicView.SettlementEvents.Single(item => item.DrawGame != null).DrawGame.Reason);
                return new SessionViewState(1, TableConnectionState.Ready, sessions[0].Binding, player, null, null, null, null);
            }
            finally
            {
                pumpCancellation.Cancel();
                foreach (Task? pump in pumps) if (pump != null) try { await pump; } catch (OperationCanceledException) { }
                foreach (TableSession? session in sessions) if (session != null) await session.CloseAsync("UNITY_REAL_DRAW_DONE", CancellationToken.None);
                await room.DisposeAsync();
            }
        }

        private void WireSettlementUi(SettlementPresenter presenter, Canvas canvas)
        {
            if (presenter.TitleText != null && presenter.PrivateLedger != null)
            {
                return;
            }

            var roundPanel = new GameObject("RoundSettlementPanel");
            roundPanel.transform.SetParent(canvas.transform, false);

            var titleGo = new GameObject("TitleText");
            titleGo.transform.SetParent(roundPanel.transform, false);
            var titleText = titleGo.AddComponent<TMPro.TextMeshProUGUI>();
            titleText.rectTransform.sizeDelta = new Vector2(800, 50);
            titleText.rectTransform.anchoredPosition = new Vector2(0, 260);

            var roundInfoGo = new GameObject("RoundInfoText");
            roundInfoGo.transform.SetParent(roundPanel.transform, false);
            var roundInfoText = roundInfoGo.AddComponent<TMPro.TextMeshProUGUI>();
            roundInfoText.rectTransform.sizeDelta = new Vector2(800, 40);
            roundInfoText.rectTransform.anchoredPosition = new Vector2(0, 210);

            var winSummaryGo = new GameObject("WinSummaryText");
            winSummaryGo.transform.SetParent(roundPanel.transform, false);
            var winSummaryText = winSummaryGo.AddComponent<TMPro.TextMeshProUGUI>();
            winSummaryText.rectTransform.sizeDelta = new Vector2(800, 40);
            winSummaryText.rectTransform.anchoredPosition = new Vector2(0, 160);

            var yakuListGo = new GameObject("YakuListText");
            yakuListGo.transform.SetParent(roundPanel.transform, false);
            var yakuListText = yakuListGo.AddComponent<TMPro.TextMeshProUGUI>();
            yakuListText.rectTransform.sizeDelta = new Vector2(800, 120);
            yakuListText.rectTransform.anchoredPosition = new Vector2(0, 70);

            var scoreBreakdownGo = new GameObject("ScoreBreakdownText");
            scoreBreakdownGo.transform.SetParent(roundPanel.transform, false);
            var scoreBreakdownText = scoreBreakdownGo.AddComponent<TMPro.TextMeshProUGUI>();
            scoreBreakdownText.rectTransform.sizeDelta = new Vector2(800, 48);
            scoreBreakdownText.rectTransform.anchoredPosition = new Vector2(0, -10);

            var paymentsGo = new GameObject("PaymentsText");
            paymentsGo.transform.SetParent(roundPanel.transform, false);
            var paymentsText = paymentsGo.AddComponent<TMPro.TextMeshProUGUI>();
            paymentsText.rectTransform.sizeDelta = new Vector2(800, 80);
            paymentsText.rectTransform.anchoredPosition = new Vector2(0, -80);

            var newScoresGo = new GameObject("NewScoresText");
            newScoresGo.transform.SetParent(roundPanel.transform, false);
            var newScoresText = newScoresGo.AddComponent<TMPro.TextMeshProUGUI>();
            newScoresText.rectTransform.sizeDelta = new Vector2(800, 40);
            newScoresText.rectTransform.anchoredPosition = new Vector2(0, -120);

            var matchSummaryRoot = new GameObject("MatchSummaryRoot");
            matchSummaryRoot.transform.SetParent(canvas.transform, false);
            var matchRankingsGo = new GameObject("MatchRankingsText");
            matchRankingsGo.transform.SetParent(matchSummaryRoot.transform, false);
            var matchRankingsText = matchRankingsGo.AddComponent<TMPro.TextMeshProUGUI>();
            matchRankingsText.rectTransform.sizeDelta = new Vector2(800, 180);
            matchRankingsText.rectTransform.anchoredPosition = new Vector2(0, -20);

            // Ledger UI
            var ledgerRoot = new GameObject("LedgerRoot");
            ledgerRoot.transform.SetParent(canvas.transform, false);
            var ledgerPresenter = ledgerRoot.AddComponent<PrivateLedgerPresenter>();

            var balanceGo = new GameObject("BalanceText");
            balanceGo.transform.SetParent(ledgerRoot.transform, false);
            var balanceText = balanceGo.AddComponent<TMPro.TextMeshProUGUI>();
            balanceText.rectTransform.sizeDelta = new Vector2(400, 30);
            balanceText.rectTransform.anchoredPosition = new Vector2(0, -140);

            var entriesGo = new GameObject("EntriesText");
            entriesGo.transform.SetParent(ledgerRoot.transform, false);
            var entriesText = entriesGo.AddComponent<TMPro.TextMeshProUGUI>();
            entriesText.rectTransform.sizeDelta = new Vector2(800, 100);
            entriesText.rectTransform.anchoredPosition = new Vector2(0, -210);

            var authStatusGo = new GameObject("AuthStatusText");
            authStatusGo.transform.SetParent(ledgerRoot.transform, false);
            var authStatusText = authStatusGo.AddComponent<TMPro.TextMeshProUGUI>();
            authStatusText.rectTransform.sizeDelta = new Vector2(400, 30);
            authStatusText.rectTransform.anchoredPosition = new Vector2(0, -270);

            var localGameGo = new GameObject("LocalGameTag");
            localGameGo.transform.SetParent(ledgerRoot.transform, false);
            var localGameTag = localGameGo.AddComponent<TMPro.TextMeshProUGUI>();
            localGameTag.rectTransform.sizeDelta = new Vector2(400, 30);
            localGameTag.rectTransform.anchoredPosition = new Vector2(0, -300);

            ledgerPresenter.Configure(
                ledgerRoot: ledgerRoot,
                balanceText: balanceText,
                entriesText: entriesText,
                authStatusText: authStatusText,
                localGameTag: localGameTag
            );

            presenter.Configure(
                titleText: titleText,
                roundInfoText: roundInfoText,
                winSummaryText: winSummaryText,
                yakuListText: yakuListText,
                scoreBreakdownText: scoreBreakdownText,
                paymentsText: paymentsText,
                newScoresText: newScoresText,
                matchSummaryRoot: matchSummaryRoot,
                matchRankingsText: matchRankingsText,
                privateLedger: ledgerPresenter
            );
        }

        [UnityTest]
        public IEnumerator LiteMatch_SettlementAutomaticallyContinuesAfterFiveSeconds() =>
            RunLiteMatchSettlement(confirm: false, finished: false);

        [UnityTest]
        public IEnumerator LiteMatch_SettlementConfirmationContinuesOnlyOnce() =>
            RunLiteMatchSettlement(confirm: true, finished: false);

        [UnityTest]
        public IEnumerator LiteMatch_FinalSettlementDoesNotContinue() =>
            RunLiteMatchSettlement(confirm: false, finished: true);

        [UnityTest]
        public IEnumerator LiteMatch_FourWindsShowsNoticeAndContinuesEarly() =>
            RunLiteMatchSettlement(confirm: false, finished: false, fourWinds: true);

        [UnityTest]
        public IEnumerator LiteMatch_InFlightRefreshPreservesRejectedContinuationRecovery() =>
            RunInFlightRefresh(started: false, faulted: false);

        [UnityTest]
        public IEnumerator LiteMatch_InFlightRefreshDoesNotSubmitTwiceOnSuccess() =>
            RunInFlightRefresh(started: true, faulted: false);

        [UnityTest]
        public IEnumerator LiteMatch_InFlightExceptionKeepsUnknownOutcomeFromReplaying() =>
            RunInFlightRefresh(started: false, faulted: true);

        private IEnumerator RunInFlightRefresh(bool started, bool faulted)
        {
            var canvas = new GameObject("LitePendingCanvas", typeof(Canvas));
            var back = new GameObject("Back", typeof(RectTransform), typeof(UnityEngine.UI.Image), typeof(UnityEngine.UI.Button));
            back.transform.SetParent(canvas.transform, false);
            var presenter = canvas.AddComponent<SettlementPresenter>();
            var nav = new RecordingLiteMatchNavigation(false)
            {
                PendingContinuation = new TaskCompletionSource<LocalGameStartResult>()
            };
            LocalLiteRunContext.Initialize(Path.Combine(Application.temporaryCachePath,
                "lite-pending-" + Guid.NewGuid().ToString("N")), "test", "test", "test");
            try
            {
                presenter.Configure(backButton: back.GetComponent<UnityEngine.UI.Button>());
                presenter.Initialize(nav);
                yield return null;
                var snapshot = new PublicSnapshot { SessionId = "pending_session", RoundId = "pending_round",
                    View = new PublicMatchView { SettlementRoundId = "pending_round" } };
                snapshot.View.SettlementEvents.Add(new PublicEventEnvelope { EventSeq = 1, DrawGame = new DrawGame { Reason = "FOUR_WINDS" } });
                var state = CreateLiteState(1, "pending_session", snapshot);
                presenter.UpdateSessionState(state);
                UiInputLifecycle.Instance.OnResume(); UiInputLifecycle.Instance.OnFocusGained();
                var button = canvas.transform.Find("LocalLiteRestartButton").GetComponent<UnityEngine.UI.Button>();
                ExecuteEvents.Execute(button.gameObject, new BaseEventData(EventSystem.current), ExecuteEvents.submitHandler);
                float deadline = Time.realtimeSinceStartup + 3f;
                while (nav.Continuations == 0 && Time.realtimeSinceStartup < deadline) yield return null;
                Assert.AreEqual(1, nav.Continuations);
                presenter.UpdateSessionState(state);
                Assert.IsFalse(button.interactable, "An in-flight request must not accept another click.");
                if (faulted) nav.PendingContinuation!.SetException(new InvalidOperationException("injected"));
                else nav.PendingContinuation!.SetResult(started ? LocalGameStartResult.Started() : LocalGameStartResult.Rejected("TEST_REJECTED"));
                yield return null;
                yield return null;
                Assert.AreEqual(1, nav.Continuations);
                Assert.AreEqual(!started && !faulted, button.interactable,
                    "A definite rejection restores interaction; an unknown outcome remains fenced.");
                if (faulted)
                {
                    nav.ContinuationEvidence = LocalLiteContinuationEvidence.NotStarted;
                    yield return null;
                    Assert.IsTrue(button.interactable, "A reconciled not-started result restores interaction.");
                    Assert.AreEqual(1, nav.Continuations, "Reconciliation must not submit a new command.");
                }
            }
            finally { UnityEngine.Object.Destroy(canvas); LocalLiteRunContext.ResetForTest(); }
        }

        [UnityTest]
        public IEnumerator LiteMatch_RevocationFencesOldCallbackAndReconnectKeepsDeadline()
        {
            var canvas = new GameObject("LiteReconnectCanvas", typeof(Canvas));
            var back = new GameObject("Back", typeof(RectTransform), typeof(UnityEngine.UI.Image), typeof(UnityEngine.UI.Button));
            back.transform.SetParent(canvas.transform, false);
            var presenter = canvas.AddComponent<SettlementPresenter>();
            var nav = new RecordingLiteMatchNavigation(false) { HoldPreparation = true };
            LocalLiteRunContext.Initialize(Path.Combine(Application.temporaryCachePath,
                "lite-reconnect-" + Guid.NewGuid().ToString("N")), "test", "test", "test");
            try
            {
                presenter.Configure(backButton: back.GetComponent<UnityEngine.UI.Button>());
                presenter.Initialize(nav);
                yield return null;
                var snapshot = new PublicSnapshot { SessionId = "reconnect_session", RoundId = "reconnect_round",
                    View = new PublicMatchView { SettlementRoundId = "reconnect_round" } };
                snapshot.View.SettlementEvents.Add(new PublicEventEnvelope { EventSeq = 1, DrawGame = new DrawGame { Reason = "FOUR_WINDS" } });
                var oldState = CreateLiteState(1, "reconnect_session", snapshot);
                double started = Time.realtimeSinceStartupAsDouble;
                presenter.UpdateSessionState(oldState);
                UiInputLifecycle.Instance.OnResume(); UiInputLifecycle.Instance.OnFocusGained();
                var button = canvas.transform.Find("LocalLiteRestartButton");
                ExecuteEvents.Execute(button.gameObject, new BaseEventData(EventSystem.current), ExecuteEvents.submitHandler);
                var dialog = canvas.GetComponentInChildren<LocalLiteOpeningPreparationDialog>();
                Assert.IsNotNull(dialog);
                var callback = (Action)typeof(LocalLiteOpeningPreparationDialog)
                    .GetField("_onReady", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!.GetValue(dialog);
                presenter.UpdateSessionState(new SessionViewState(1, TableConnectionState.Closed, null, null, null, null, null, null));
                presenter.UpdateSessionState(oldState);
                callback();
                Assert.AreEqual(0, nav.Continuations);
                yield return new WaitForSecondsRealtime(.3f);
                presenter.UpdateSessionState(CreateLiteState(1, "reconnect_session", snapshot, connectionEpoch: 2));
                while (Time.realtimeSinceStartupAsDouble < started + 1.9) yield return null;
                Assert.AreEqual(2, nav.Preparations);
                Assert.That(nav.PreparedAt - started, Is.InRange(1.45, 1.85));
                Assert.AreEqual(0, nav.Continuations);
            }
            finally { UnityEngine.Object.Destroy(canvas); LocalLiteRunContext.ResetForTest(); }
        }

        [UnityTest]
        public IEnumerator LiteMatch_FinalRankingKeepsAuthoritativeTieOrderAndReason()
        {
            var canvas = new GameObject("LiteRankingCanvas", typeof(Canvas));
            var back = new GameObject("Back", typeof(RectTransform), typeof(UnityEngine.UI.Image), typeof(UnityEngine.UI.Button));
            back.transform.SetParent(canvas.transform, false);
            var presenter = canvas.AddComponent<SettlementPresenter>();
            var root = new GameObject("RankRoot"); root.transform.SetParent(canvas.transform, false);
            var ranks = new GameObject("Ranks").AddComponent<TMPro.TextMeshProUGUI>();
            ranks.transform.SetParent(root.transform, false);
            LocalLiteRunContext.Initialize(Path.Combine(Application.temporaryCachePath,
                "lite-rank-" + Guid.NewGuid().ToString("N")), "test", "test", "test");
            try
            {
                presenter.Configure(matchSummaryRoot: root, matchRankingsText: ranks, backButton: back.GetComponent<UnityEngine.UI.Button>());
                presenter.Initialize(new RecordingLiteMatchNavigation(true, "ROUND_LIMIT"));
                yield return null;
                var snapshot = new PublicSnapshot { SessionId = "rank_session", RoundId = "rank_round",
                    View = new PublicMatchView { SettlementRoundId = "rank_round" } };
                snapshot.View.SettlementEvents.Add(new PublicEventEnvelope { DrawGame = new DrawGame { Reason = "FOUR_WINDS" } });
                presenter.UpdateSessionState(CreateLiteState(1, "rank_session", snapshot));
                Assert.IsTrue(root.activeSelf);
                StringAssert.Contains("ROUND_LIMIT", ranks.text);
                StringAssert.Contains("★ 1. 席位3: 27000点", ranks.text);
                Assert.Less(ranks.text.IndexOf("3. 席位1: 24000点", StringComparison.Ordinal),
                    ranks.text.IndexOf("4. 席位2: 24000点", StringComparison.Ordinal));
            }
            finally { UnityEngine.Object.Destroy(canvas); LocalLiteRunContext.ResetForTest(); }
        }

        [UnityTest]
        public IEnumerator LiteMatch_RevokedPlayerCannotContinueWithOnlyPublicSnapshot()
        {
            var canvas = new GameObject("LiteRevokedCanvas", typeof(Canvas));
            var back = new GameObject("Back", typeof(RectTransform), typeof(UnityEngine.UI.Image), typeof(UnityEngine.UI.Button));
            back.transform.SetParent(canvas.transform, false);
            var presenter = canvas.AddComponent<SettlementPresenter>();
            var nav = new RecordingLiteMatchNavigation(false);
            LocalLiteRunContext.Initialize(Path.Combine(Application.temporaryCachePath,
                "lite-revoked-" + Guid.NewGuid().ToString("N")), "test", "test", "test");
            try
            {
                presenter.Configure(backButton: back.GetComponent<UnityEngine.UI.Button>());
                presenter.Initialize(nav);
                yield return null;
                var snapshot = new PublicSnapshot { SessionId = "revoked_session", RoundId = "revoked_round",
                    View = new PublicMatchView { SettlementRoundId = "revoked_round" } };
                snapshot.View.SettlementEvents.Add(new PublicEventEnvelope { DrawGame = new DrawGame { Reason = "FOUR_WINDS" } });
                presenter.UpdateSessionState(new SessionViewState(1, TableConnectionState.Ready,
                    CreateBinding("revoked_session", role: ProtocolRole.Player, seat: 0), null, snapshot, null, null, null));
                var button = canvas.transform.Find("LocalLiteRestartButton");
                Assert.IsFalse(button.gameObject.activeSelf);
                yield return new WaitForSecondsRealtime(1.7f);
                Assert.AreEqual(0, nav.Preparations);
                Assert.AreEqual(0, nav.Continuations);
                presenter.UpdateSessionState(new SessionViewState(2, TableConnectionState.Ready,
                    CreateBinding("revoked_session", role: ProtocolRole.Spectator), null, snapshot, null, null, null));
                Assert.IsFalse(button.gameObject.activeSelf);
                yield return new WaitForSecondsRealtime(1.7f);
                Assert.AreEqual(0, nav.Preparations);
                Assert.AreEqual(0, nav.Continuations);
            }
            finally { UnityEngine.Object.Destroy(canvas); LocalLiteRunContext.ResetForTest(); }
        }

        [UnityTest]
        public IEnumerator LiteMatch_OlderRoundProjectionCannotRestorePriorRound()
        {
            var canvas = new GameObject("LiteOrderCanvas", typeof(Canvas));
            var back = new GameObject("Back", typeof(RectTransform), typeof(UnityEngine.UI.Image), typeof(UnityEngine.UI.Button));
            back.transform.SetParent(canvas.transform, false);
            var presenter = canvas.AddComponent<SettlementPresenter>();
            var info = new GameObject("Info").AddComponent<TMPro.TextMeshProUGUI>();
            info.transform.SetParent(canvas.transform, false);
            LocalLiteRunContext.Initialize(Path.Combine(Application.temporaryCachePath,
                "lite-order-" + Guid.NewGuid().ToString("N")), "test", "test", "test");
            try
            {
                presenter.Configure(roundInfoText: info, backButton: back.GetComponent<UnityEngine.UI.Button>());
                presenter.Initialize(new RecordingLiteMatchNavigation(false));
                yield return null;
                var snapshot = new PublicSnapshot { SessionId = "order_session", RoundId = "order_a",
                    View = new PublicMatchView { SettlementRoundId = "order_a" } };
                snapshot.View.SettlementEvents.Add(new PublicEventEnvelope { EventSeq = 2, DrawGame = new DrawGame { Reason = "FOUR_WINDS" } });
                var oldState = CreateLiteState(1, "order_session", snapshot);
                presenter.UpdateSessionState(oldState);
                snapshot.RoundId = "order_b"; snapshot.View.SettlementRoundId = "order_b";
                snapshot.View.SettlementEvents.Clear();
                snapshot.View.SettlementEvents.Add(new PublicEventEnvelope { EventSeq = 3, DrawGame = new DrawGame { Reason = "FOUR_WINDS" } });
                presenter.UpdateSessionState(CreateLiteState(1, "order_session", snapshot));
                presenter.UpdateSessionState(oldState);
                StringAssert.Contains("order_b", info.text);
                StringAssert.DoesNotContain("order_a", info.text);
            }
            finally { UnityEngine.Object.Destroy(canvas); LocalLiteRunContext.ResetForTest(); }
        }

        [UnityTest]
        public IEnumerator LiteMatch_NewOwnerInvalidatesPreparationAndOldOwnerCannotRestoreIt()
        {
            var canvas = new GameObject("LiteEpochCanvas", typeof(Canvas));
            var back = new GameObject("Back", typeof(RectTransform), typeof(UnityEngine.UI.Image), typeof(UnityEngine.UI.Button));
            back.transform.SetParent(canvas.transform, false);
            var presenter = canvas.AddComponent<SettlementPresenter>();
            var title = new GameObject("Title").AddComponent<TMPro.TextMeshProUGUI>();
            title.transform.SetParent(canvas.transform, false);
            var nav = new RecordingLiteMatchNavigation(false) { HoldPreparation = true };
            LocalLiteRunContext.Initialize(Path.Combine(Application.temporaryCachePath,
                "lite-epoch-" + Guid.NewGuid().ToString("N")), "test", "test", "test");
            try
            {
                presenter.Configure(titleText: title, backButton: back.GetComponent<UnityEngine.UI.Button>());
                presenter.Initialize(nav);
                yield return null;
                var snapshot = new PublicSnapshot { SessionId = "epoch_session", RoundId = "epoch_round",
                    View = new PublicMatchView { SettlementRoundId = "epoch_round" } };
                snapshot.View.SettlementEvents.Add(new PublicEventEnvelope { EventSeq = 1, DrawGame = new DrawGame { Reason = "FOUR_WINDS" } });
                var oldState = CreateLiteState(1, "epoch_session", snapshot);
                presenter.UpdateSessionState(oldState);
                UiInputLifecycle.Instance.OnResume(); UiInputLifecycle.Instance.OnFocusGained();
                var button = canvas.transform.Find("LocalLiteRestartButton");
                ExecuteEvents.Execute(button.gameObject, new BaseEventData(EventSystem.current), ExecuteEvents.submitHandler);
                var dialog = canvas.GetComponentInChildren<LocalLiteOpeningPreparationDialog>();
                Assert.IsNotNull(dialog);
                var callback = (Action)typeof(LocalLiteOpeningPreparationDialog)
                    .GetField("_onReady", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!.GetValue(dialog);
                presenter.UpdateSessionState(CreateLiteState(1, "epoch_session", snapshot, ownerEpoch: 2));
                presenter.UpdateSessionState(oldState);
                callback();
                yield return null;
                Assert.AreEqual(0, nav.Continuations);
                Assert.IsNull(canvas.GetComponentInChildren<LocalLiteOpeningPreparationDialog>());
            }
            finally
            {
                UnityEngine.Object.Destroy(canvas);
                LocalLiteRunContext.ResetForTest();
            }
        }

        [UnityTest]
        public IEnumerator LiteMatch_LateFourWindsUsesOriginalCountdownStart()
        {
            var canvas = new GameObject("LiteWindsCanvas", typeof(Canvas));
            var back = new GameObject("Back", typeof(RectTransform), typeof(UnityEngine.UI.Image), typeof(UnityEngine.UI.Button));
            back.transform.SetParent(canvas.transform, false);
            var presenter = canvas.AddComponent<SettlementPresenter>();
            var title = new GameObject("Title").AddComponent<TMPro.TextMeshProUGUI>();
            title.transform.SetParent(canvas.transform, false);
            var nav = new RecordingLiteMatchNavigation(false);
            LocalLiteRunContext.Initialize(Path.Combine(Application.temporaryCachePath,
                "lite-late-winds-" + Guid.NewGuid().ToString("N")), "test", "test", "test");
            try
            {
                presenter.Configure(titleText: title, backButton: back.GetComponent<UnityEngine.UI.Button>());
                presenter.Initialize(nav);
                yield return null;
                var snapshot = new PublicSnapshot { SessionId = "winds_session", RoundId = "winds_round",
                    View = new PublicMatchView { SettlementRoundId = "winds_round" } };
                var score = new ScoreSettled();
                score.NewScores.Add(new ScoreView { Seat = 0, Score = 25000 });
                snapshot.View.SettlementEvents.Add(new PublicEventEnvelope { EventSeq = 1, ScoreSettled = score });
                double started = Time.realtimeSinceStartupAsDouble;
                presenter.UpdateSessionState(CreateLiteState(1, "winds_session", snapshot));
                yield return new WaitForSecondsRealtime(.3f);
                snapshot.View.SettlementEvents.Clear();
                snapshot.View.SettlementEvents.Add(new PublicEventEnvelope { EventSeq = 2, DrawGame = new DrawGame { Reason = "FOUR_WINDS" } });
                presenter.UpdateSessionState(CreateLiteState(1, "winds_session", snapshot));
                while (Time.realtimeSinceStartupAsDouble < started + 2.1) yield return null;
                Assert.AreEqual(1, nav.Preparations);
                Assert.That(nav.PreparedAt - started, Is.InRange(1.45, 1.95));
            }
            finally
            {
                UnityEngine.Object.Destroy(canvas);
                LocalLiteRunContext.ResetForTest();
            }
        }

        [UnityTest]
        public IEnumerator LiteMatch_RealHostDrawProjectionSurvivesAuthorityConflictAndRevocation()
        {
            string saveRoot = Path.Combine(Application.temporaryCachePath, "real-draw-" + Guid.NewGuid().ToString("N"));
            Task<SessionViewState> capture = CaptureRealExhaustiveState(saveRoot);
            while (!capture.IsCompleted) yield return null;
            if (capture.IsFaulted) throw capture.Exception!;
            SessionViewState state = capture.Result;
            PlayerSnapshot player = state.PlayerSnapshot!;
            SessionBindingView binding = state.Binding!;
            long[] final = player.PublicView.Board.Scores.OrderBy(item => item.Seat).Select(item => item.Score).ToArray();
            Assert.AreEqual(4, final.Length);
            Assert.AreEqual(100000, final.Sum());
            Assert.Greater(final[0], 25000);
            long[] deltas = final.Select(value => value - 25000).ToArray();
            var root = new GameObject("RealDrawIsolation", typeof(Canvas));
            var back = new GameObject("Back", typeof(RectTransform), typeof(UnityEngine.UI.Image), typeof(UnityEngine.UI.Button));
            back.transform.SetParent(root.transform, false);
            var payments = new GameObject("Payments").AddComponent<TMPro.TextMeshProUGUI>();
            payments.transform.SetParent(root.transform, false);
            var scores = new GameObject("Scores").AddComponent<TMPro.TextMeshProUGUI>();
            scores.transform.SetParent(root.transform, false);
            var details = new GameObject("Details").AddComponent<TMPro.TextMeshProUGUI>();
            details.transform.SetParent(root.transform, false);
            var ledgerRoot = new GameObject("PrivateLedger"); ledgerRoot.transform.SetParent(root.transform, false);
            var ledger = ledgerRoot.AddComponent<PrivateLedgerPresenter>(); ledger.Configure(ledgerRoot: ledgerRoot);
            var presenter = root.AddComponent<SettlementPresenter>();
            var nav = new RecordingLiteMatchNavigation(false) { HoldPreparation = true,
                DisplayedScores = new long[] { 25000, 25000, 25000, 25000 } };
            nav.CurrentMatchProgress = new LocalLiteMatchProgress(1, 0, 0, final, false, Array.Empty<int>(),
                new LocalLiteRoundSettlementSummary(player.RoundId, final, deltas));
            LocalLiteRunContext.Initialize(Path.Combine(Application.temporaryCachePath,
                "real-draw-ui-" + Guid.NewGuid().ToString("N")), "test", "test", "test");
            try
            {
                presenter.Configure(scoreBreakdownText: details, paymentsText: payments, newScoresText: scores,
                    privateLedger: ledger, backButton: back.GetComponent<UnityEngine.UI.Button>());
                presenter.Initialize(nav);
                yield return null;
                presenter.UpdateSessionState(state);
                Assert.IsTrue(ledger.IsVisible, "The authorized real-host private ledger must initially be visible.");
                Assert.IsTrue(details.text.Contains("席位0"), "The real authorized tenpai must be shown.");
                Assert.IsTrue(payments.text.Contains("席位0"), "The real host settlement must be shown.");
                yield return new WaitForSecondsRealtime(.75f);
                for (int seat = 0; seat < 4; seat++)
                {
                    string expectedScore = $"席位{seat}: {final[seat]}点";
                    StringAssert.Contains(expectedScore, scores.text);
                    Assert.AreEqual(scores.text.IndexOf(expectedScore, StringComparison.Ordinal),
                        scores.text.LastIndexOf(expectedScore, StringComparison.Ordinal), "Each authoritative score must appear once.");
                }
                var deadlineField = typeof(SettlementPresenter).GetField("_continueAt", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!;
                double originalDeadline = (double)deadlineField.GetValue(presenter)!;
                UiInputLifecycle.Instance.OnResume(); UiInputLifecycle.Instance.OnFocusGained();
                var button = root.transform.Find("LocalLiteRestartButton");
                ExecuteEvents.Execute(button.gameObject, new BaseEventData(EventSystem.current), ExecuteEvents.submitHandler);
                var dialog = root.GetComponentInChildren<LocalLiteOpeningPreparationDialog>();
                Assert.IsNotNull(dialog);
                var callback = (Action)typeof(LocalLiteOpeningPreparationDialog).GetField("_onReady", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!.GetValue(dialog);
                TableSessionBinding RebuildBinding(ulong connectionEpoch, string sessionId, string roomId) =>
                    new TableSessionBinding(new SessionId(sessionId), new RoomId(roomId), binding.TableId,
                        (ProtocolRole)binding.Role, binding.SeatId, new ConnectionEpoch(connectionEpoch), new OwnerEpoch(binding.OwnerEpoch),
                        new BindingEpoch(binding.BindingEpoch), new RequestScope(new RequestScopeId(binding.ScopeId), binding.AccountId,
                            (ProtocolRole)binding.Role, new RoomId(roomId), 1000, 2000),
                        new StreamBaseline(new StateVersion(player.StateVersion), new EventSeq(player.EventSeq),
                            new StreamCursor(new StreamVersion(player.Cursor.StreamVersion), new ProjectionSeq(player.Cursor.ProjectionSeq))));
                var originalBinding = RebuildBinding(binding.ConnectionEpoch, binding.SessionId, binding.RoomId);
                var conflict = player.Clone();
                var drawEnvelope = conflict.PublicView.SettlementEvents.Single(item => item.DrawGame != null);
                var duplicate = drawEnvelope.Clone(); duplicate.DrawGame.Reason = "FOUR_WINDS";
                conflict.PublicView.SettlementEvents.Add(duplicate);
                presenter.UpdateSessionState(new SessionViewState(1, TableConnectionState.Ready, originalBinding, conflict, null, null, null, null));
                callback(); Assert.AreEqual(0, nav.Continuations);
                Assert.IsFalse(button.gameObject.activeSelf);
                presenter.UpdateSessionState(new SessionViewState(1, TableConnectionState.Ready, originalBinding, player, null, null, null, null, isFullBaseline: true));
                for (int seat = 0; seat < 4; seat++) StringAssert.Contains($"席位{seat}: {final[seat]}点", scores.text);
                Assert.AreEqual(originalDeadline, (double)deadlineField.GetValue(presenter)!);
                presenter.UpdateSessionState(new SessionViewState(1, TableConnectionState.Closed, null, null, null, null, null, null));
                Assert.IsFalse(ledger.IsVisible); Assert.IsEmpty(payments.text); Assert.IsEmpty(scores.text);
                var reconnected = RebuildBinding(binding.ConnectionEpoch + 1, binding.SessionId, binding.RoomId);
                presenter.UpdateSessionState(new SessionViewState(1, TableConnectionState.Ready, reconnected, player, null, null, null, null, isFullBaseline: true));
                Assert.AreEqual(originalDeadline, (double)deadlineField.GetValue(presenter)!);
                callback(); Assert.AreEqual(0, nav.Continuations);
                var foreign = player.Clone(); foreign.SessionId = "foreign-session";
                foreign.PublicView.SettlementRoundId = "foreign-round"; foreign.RoundId = "foreign-round";
                foreign.PublicView.SettlementEvents.Clear();
                presenter.UpdateSessionState(new SessionViewState(2, TableConnectionState.Ready,
                    RebuildBinding(binding.ConnectionEpoch + 1, "foreign-session", "foreign-room"), foreign, null, null, null, null));
                Assert.IsEmpty(payments.text); Assert.IsEmpty(scores.text);
                Debug.Log($"[R7_REAL_DRAW] scoreCount={final.Length} total={final.Sum()} tenpaiCount={player.PublicView.SettlementEvents.Single(item => item.DrawGame != null).DrawGame.TenpaiPlayers.Count}");
            }
            finally { UnityEngine.Object.Destroy(root); LocalLiteRunContext.ResetForTest(); }
        }

        [UnityTest]
        public IEnumerator LiteMatch_DrawPaymentsConflictReauthorizationAndTableSwitchAreIsolated()
        {
            var root = new GameObject("DrawIsolation", typeof(Canvas));
            var back = new GameObject("Back", typeof(RectTransform), typeof(UnityEngine.UI.Image), typeof(UnityEngine.UI.Button));
            back.transform.SetParent(root.transform, false);
            var payments = new GameObject("Payments").AddComponent<TMPro.TextMeshProUGUI>();
            payments.transform.SetParent(root.transform, false);
            var scores = new GameObject("Scores").AddComponent<TMPro.TextMeshProUGUI>();
            scores.transform.SetParent(root.transform, false);
            var details = new GameObject("Details").AddComponent<TMPro.TextMeshProUGUI>();
            details.transform.SetParent(root.transform, false);
            var presenter = root.AddComponent<SettlementPresenter>();
            var nav = new RecordingLiteMatchNavigation(false) { HoldPreparation = true };
            LocalLiteRunContext.Initialize(Path.Combine(Application.temporaryCachePath,
                "draw-isolation-" + Guid.NewGuid().ToString("N")), "test", "test", "test");
            try
            {
                presenter.Configure(scoreBreakdownText: details, paymentsText: payments, newScoresText: scores,
                    backButton: back.GetComponent<UnityEngine.UI.Button>());
                presenter.Initialize(nav);
                yield return null;
                var snapshot = new PublicSnapshot { SessionId = "draw_session", RoundId = "draw_round",
                    View = new PublicMatchView { SettlementRoundId = "draw_round", Board = new PublicBoardView() } };
                var settled = new ScoreSettled();
                foreach (int seat in new[] { 0, 2, 3 }) settled.Payments.Add(new PaymentView { FromSeat = seat, ToSeat = 1, Amount = 1000 });
                for (int seat = 0; seat < 4; seat++) settled.NewScores.Add(new ScoreView { Seat = seat, Score = seat == 1 ? 28000 : 24000 });
                snapshot.View.SettlementEvents.Add(new PublicEventEnvelope { EventSeq = 2, ScoreSettled = settled });
                presenter.UpdateSessionState(CreateLiteState(1, "draw_session", snapshot));
                snapshot.View.SettlementEvents.Clear();
                var draw = new DrawGame { Reason = "EXHAUSTIVE" };
                draw.TenpaiPlayers.Add(1);
                snapshot.View.SettlementEvents.Add(new PublicEventEnvelope { EventSeq = 1, DrawGame = draw });
                presenter.UpdateSessionState(CreateLiteState(1, "draw_session", snapshot));
                StringAssert.Contains("席位1", details.text);
                StringAssert.Contains("席位0 -> 席位1: 1000点", payments.text);
                StringAssert.Contains("席位1: 28000点", scores.text);
                var deadlineField = typeof(SettlementPresenter).GetField("_continueAt", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!;
                double originalDeadline = (double)deadlineField.GetValue(presenter)!;
                UiInputLifecycle.Instance.OnResume(); UiInputLifecycle.Instance.OnFocusGained();
                var button = root.transform.Find("LocalLiteRestartButton");
                ExecuteEvents.Execute(button.gameObject, new BaseEventData(EventSystem.current), ExecuteEvents.submitHandler);
                var dialog = root.GetComponentInChildren<LocalLiteOpeningPreparationDialog>();
                Assert.IsNotNull(dialog);
                var callback = (Action)typeof(LocalLiteOpeningPreparationDialog).GetField("_onReady", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!.GetValue(dialog);
                var conflicting = settled.Clone(); conflicting.Payments[0].Amount = 2000;
                snapshot.View.SettlementEvents.Add(new PublicEventEnvelope { EventSeq = 2, ScoreSettled = conflicting });
                presenter.UpdateSessionState(CreateLiteState(1, "draw_session", snapshot));
                callback();
                Assert.AreEqual(0, nav.Continuations);
                Assert.IsFalse(button.gameObject.activeSelf);
                snapshot.View.SettlementEvents.Clear();
                snapshot.View.SettlementEvents.Add(new PublicEventEnvelope { EventSeq = 1, DrawGame = draw.Clone() });
                snapshot.View.SettlementEvents.Add(new PublicEventEnvelope { EventSeq = 2, ScoreSettled = settled.Clone() });
                var player = new PlayerSnapshot { SessionId = "draw_session", RoundId = "draw_round",
                    PrivateView = new PlayerPrivateView { Seat = 0, Control = new PlayerControlView { ControlEpoch = 1 } } };
                presenter.UpdateSessionState(new SessionViewState(1, TableConnectionState.Ready,
                    CreateBinding("draw_session", role: ProtocolRole.Player, seat: 0), player, snapshot, null, null, null, isFullBaseline: true));
                StringAssert.Contains("席位1: 28000点", scores.text);
                Assert.AreEqual(originalDeadline, (double)deadlineField.GetValue(presenter)!);
                presenter.UpdateSessionState(new SessionViewState(1, TableConnectionState.Closed, null, null, null, null, null, null));
                Assert.IsEmpty(payments.text); Assert.IsEmpty(scores.text);
                presenter.UpdateSessionState(CreateLiteState(1, "draw_session", snapshot, connectionEpoch: 2));
                Assert.AreEqual(originalDeadline, (double)deadlineField.GetValue(presenter)!);
                callback(); Assert.AreEqual(0, nav.Continuations);
                var other = new PublicSnapshot { SessionId = "other_session", RoundId = "other_round",
                    View = new PublicMatchView { SettlementRoundId = "other_round" } };
                other.View.SettlementEvents.Add(new PublicEventEnvelope { EventSeq = 3, DrawGame = new DrawGame { Reason = "FOUR_WINDS" } });
                presenter.UpdateSessionState(CreateLiteState(2, "other_session", other));
                StringAssert.DoesNotContain("28000", scores.text);
                StringAssert.DoesNotContain("1000点", payments.text);
            }
            finally { UnityEngine.Object.Destroy(root); LocalLiteRunContext.ResetForTest(); }
        }

        [UnityTest]
        public IEnumerator LiteMatch_SettlementEventsMergeAcrossBatchesInBothOrders()
        {
            foreach (bool scoreFirst in new[] { true, false })
            {
                var canvas = new GameObject("LiteMergeCanvas", typeof(Canvas));
                var back = new GameObject("Back", typeof(RectTransform), typeof(UnityEngine.UI.Image), typeof(UnityEngine.UI.Button));
                back.transform.SetParent(canvas.transform, false);
                var presenter = canvas.AddComponent<SettlementPresenter>();
                var payments = new GameObject("Payments").AddComponent<TMPro.TextMeshProUGUI>();
                payments.transform.SetParent(canvas.transform, false);
                var win = new GameObject("Win").AddComponent<TMPro.TextMeshProUGUI>();
                win.transform.SetParent(canvas.transform, false);
                LocalLiteRunContext.Initialize(Path.Combine(Application.temporaryCachePath,
                    "lite-merge-" + Guid.NewGuid().ToString("N")), "test", "test", "test");
                try
                {
                    presenter.Configure(winSummaryText: win, paymentsText: payments, backButton: back.GetComponent<UnityEngine.UI.Button>());
                    presenter.Initialize(new RecordingLiteMatchNavigation(false));
                    yield return null;
                    var snapshot = new PublicSnapshot { SessionId = "merge_session", RoundId = "merge_round",
                        View = new PublicMatchView { SettlementRoundId = "merge_round" } };
                    var score = new PublicEventEnvelope { EventSeq = 2, ScoreSettled = new ScoreSettled() };
                    score.ScoreSettled.Payments.Add(new PaymentView { FromSeat = 1, ToSeat = 0, Amount = 1000 });
                    score.ScoreSettled.NewScores.Add(new ScoreView { Seat = 0, Score = 26000 });
                    var tsumo = new PublicEventEnvelope { EventSeq = 1, TsumoWin = new TsumoWin { Player = 0, Score = 1000 } };
                    snapshot.View.SettlementEvents.Add(scoreFirst ? score : tsumo);
                    presenter.UpdateSessionState(CreateLiteState(1, "merge_session", snapshot));
                    snapshot.View.SettlementEvents.Clear();
                    snapshot.View.SettlementEvents.Add(scoreFirst ? tsumo : score);
                    presenter.UpdateSessionState(CreateLiteState(1, "merge_session", snapshot));
                    StringAssert.Contains("胜者席位: 0", win.text);
                    StringAssert.Contains("席位1 -> 席位0: 1000点", payments.text);
                }
                finally
                {
                    UnityEngine.Object.Destroy(canvas);
                    LocalLiteRunContext.ResetForTest();
                }
                yield return null;
            }
        }

        [UnityTest]
        public IEnumerator LiteMatch_DuplicateSceneInitializationPreservesScoresAndDeadline()
        {
            var root = new GameObject("DuplicateSettlement", typeof(Canvas));
            var panel = new GameObject("RoundSettlementPanel", typeof(RectTransform), typeof(UnityEngine.UI.Image));
            panel.transform.SetParent(root.transform, false);
            var info = new GameObject("Info").AddComponent<TMPro.TextMeshProUGUI>();
            info.transform.SetParent(panel.transform, false);
            var scores = new GameObject("Scores").AddComponent<TMPro.TextMeshProUGUI>();
            scores.transform.SetParent(panel.transform, false);
            var back = new GameObject("Back", typeof(RectTransform), typeof(UnityEngine.UI.Image), typeof(UnityEngine.UI.Button));
            back.transform.SetParent(root.transform, false);
            var presenter = root.AddComponent<SettlementPresenter>();
            var nav = new RecordingLiteMatchNavigation(false) { DisplayedScores = new long[] { 25000, 25000, 25000, 24000 } };
            var snapshot = new PublicSnapshot { RoundId = "duplicate_round", View = new PublicMatchView { SettlementRoundId = "duplicate_round", Board = new PublicBoardView() } };
            var settled = new ScoreSettled();
            for (int seat = 0; seat < 4; seat++) settled.NewScores.Add(new ScoreView { Seat = seat, Score = seat == 3 ? 25500 : 25000 });
            snapshot.View.SettlementEvents.Add(new PublicEventEnvelope { ScoreSettled = settled });
            var session = new FixedSessionView(CreateLiteState(1, "duplicate_session", snapshot));
            LocalLiteRunContext.Initialize(Path.Combine(Application.temporaryCachePath, "duplicate-settlement-" + Guid.NewGuid().ToString("N")), "test", "test", "test");
            try
            {
                presenter.Configure(roundInfoText: info, newScoresText: scores, backButton: back.GetComponent<UnityEngine.UI.Button>());
                presenter.Initialize(nav, session);
                yield return null;
                var deadlineField = typeof(SettlementPresenter).GetField("_continueAt", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!;
                var fromField = typeof(SettlementPresenter).GetField("_scoreFrom", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!;
                var deadline = (double)deadlineField.GetValue(presenter)!;
                Assert.IsNull(nav.DisplayedScores);
                Assert.AreEqual(24000, ((long[])fromField.GetValue(presenter)!)[3]);
                presenter.Initialize(nav, session);
                Assert.AreEqual(deadline, (double)deadlineField.GetValue(presenter)!);
                Assert.AreEqual(24000, ((long[])fromField.GetValue(presenter)!)[3]);
                yield return new WaitForSecondsRealtime(.75f);
                StringAssert.Contains("席位3: 25500点 (+1500)", scores.text);
                var other = new FixedSessionView(CreateLiteState(2, "other_session", snapshot));
                presenter.Initialize(nav, other);
                Assert.IsNull(fromField.GetValue(presenter), "A new session must not inherit the prior score bridge.");
            }
            finally { UnityEngine.Object.Destroy(root); LocalLiteRunContext.ResetForTest(); }
        }

        [UnityTest]
        public IEnumerator LiteMatch_AuthorizedWinPaymentAndStickAwardAreDistinct()
        {
            LocalLiteRunContext.Initialize(Path.Combine(Application.temporaryCachePath,
                "payment-lines-" + Guid.NewGuid().ToString("N")), "test", "test", "test");
            var root = new GameObject("PaymentLines", typeof(Canvas));
            var back = new GameObject("Back", typeof(RectTransform), typeof(UnityEngine.UI.Image), typeof(UnityEngine.UI.Button));
            back.transform.SetParent(root.transform, false);
            var payments = new GameObject("Payments").AddComponent<TMPro.TextMeshProUGUI>(); payments.transform.SetParent(root.transform, false);
            var scores = new GameObject("Scores").AddComponent<TMPro.TextMeshProUGUI>(); scores.transform.SetParent(root.transform, false);
            var presenter = root.AddComponent<SettlementPresenter>();
            try
            {
                foreach (bool tsumo in new[] { false, true })
                {
                    string id = tsumo ? "payment-tsumo" : "payment-ron";
                    long[] stage = tsumo ? new long[] { 96000, -32000, -32000, -32000 } : new long[] { 13000, -12000, 0, 0 };
                    long[] total = tsumo ? stage : new long[] { 12000, -12000, 0, 0 };
                    long[] final = total.Select(value => 25000 + value).ToArray();
                    var nav = new RecordingLiteMatchNavigation(false) { CurrentMatchProgress =
                        new LocalLiteMatchProgress(1, 0, 0, final, false, Array.Empty<int>(),
                            new LocalLiteRoundSettlementSummary(id, final, total, 0, tsumo ? -1 : 1, stage, tsumo ? 0 : 1000)) };
                    presenter.Configure(paymentsText: payments, newScoresText: scores, backButton: back.GetComponent<UnityEngine.UI.Button>());
                    presenter.Initialize(nav);
                    yield return null;
                    var snapshot = new PublicSnapshot { SessionId = "pay_session", RoundId = id,
                        View = new PublicMatchView { SettlementRoundId = id, Board = new PublicBoardView() } };
                    snapshot.View.SettlementEvents.Add(tsumo
                        ? new PublicEventEnvelope { EventSeq = 1, TsumoWin = new TsumoWin { Player = 0 } }
                        : new PublicEventEnvelope { EventSeq = 1, RonWin = new RonWin { Winner = 0, Loser = 1 } });
                    presenter.UpdateSessionState(CreateLiteState(1, "pay_session", snapshot));
                    if (tsumo)
                    {
                        for (int seat = 1; seat <= 3; seat++) StringAssert.Contains($"席位{seat} -> 席位0: 32000点", payments.text);
                    }
                    else
                    {
                        StringAssert.Contains("席位1 -> 席位0: 12000点", payments.text);
                        StringAssert.Contains("席位0获得供托: 1000点", payments.text);
                        StringAssert.Contains("席位0: +12000点", payments.text);
                        StringAssert.DoesNotContain("席位2 ->", payments.text);
                        StringAssert.DoesNotContain("席位3 ->", payments.text);
                        var scoreEvent = new ScoreSettled();
                        scoreEvent.Payments.Add(new PaymentView { FromSeat = 1, ToSeat = 0, Amount = 12000 });
                        snapshot.View.SettlementEvents.Add(new PublicEventEnvelope { EventSeq = 2, ScoreSettled = scoreEvent });
                        presenter.UpdateSessionState(CreateLiteState(1, "pay_session", snapshot));
                        StringAssert.Contains("席位1 -> 席位0: 12000点", payments.text);
                        StringAssert.Contains("席位0获得供托: 1000点", payments.text);
                        StringAssert.Contains("席位0: +12000点", payments.text);
                    }
                    nav.CurrentMatchProgress = new LocalLiteMatchProgress(1, 0, 0, final, false, Array.Empty<int>(),
                        new LocalLiteRoundSettlementSummary("wrong-round", final, total, 0, 1, stage, 1000));
                    presenter.UpdateSessionState(CreateLiteState(1, "pay_session", snapshot));
                    StringAssert.DoesNotContain("获得供托", payments.text);
                    presenter.UpdateSessionState(new SessionViewState(1, TableConnectionState.Closed, null, null, null, null, null, null));
                    Assert.IsEmpty(payments.text);
                }
            }
            finally { UnityEngine.Object.Destroy(root); LocalLiteRunContext.ResetForTest(); }
        }

        [UnityTest]
        public IEnumerator LiteMatch_ControlledSettlementSamplesAtBothViewportsAndFrameTargets()
        {
            LocalLiteRunContext.Initialize(Path.Combine(Application.temporaryCachePath,
                "settlement-samples-" + Guid.NewGuid().ToString("N")), "test", "test", "test");
            var app = AppRoot.EnsureInitialized(new AppConfig());
            yield return LoadSceneAsync(app, SceneId.Settlement);
            var presenter = UnityEngine.Object.FindFirstObjectByType<SettlementPresenter>();
            Assert.IsNotNull(presenter);
            var canvas = presenter.GetComponentInParent<Canvas>();
            Assert.IsNotNull(canvas);
            int previousRate = Application.targetFrameRate;
            int previousVsync = QualitySettings.vSyncCount;
            try
            {
                var nav = new RecordingLiteMatchNavigation(false) { DisplayedScores = new long[] { 25000, 25000, 25000, 24000 } };
                presenter.Initialize(nav);
                yield return null;
                var snapshot = new PublicSnapshot { SessionId = "sample_session", RoundId = "sample_round",
                    View = new PublicMatchView { SettlementRoundId = "sample_round", Board = new PublicBoardView { DealerSeat = 2, Honba = 1, RiichiSticks = 1 } } };
                var draw = new DrawGame { Reason = "EXHAUSTIVE_DRAW" }; draw.TenpaiPlayers.Add(3);
                snapshot.View.SettlementEvents.Add(new PublicEventEnvelope { EventSeq = 1, DrawGame = draw });
                var settled = new ScoreSettled();
                settled.Payments.Add(new PaymentView { FromSeat = 0, ToSeat = 3, Amount = 1000 });
                settled.Payments.Add(new PaymentView { FromSeat = 1, ToSeat = 3, Amount = 1000 });
                settled.Payments.Add(new PaymentView { FromSeat = 2, ToSeat = 3, Amount = 1000 });
                long[] finals = { 24000, 24000, 24000, 27000 };
                for (int seat = 0; seat < 4; seat++) settled.NewScores.Add(new ScoreView { Seat = seat, Score = finals[seat] });
                snapshot.View.SettlementEvents.Add(new PublicEventEnvelope { EventSeq = 2, ScoreSettled = settled });
                presenter.UpdateSessionState(CreateLiteState(1, "sample_session", snapshot));
                var flags = System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic;
                var scoreStart = typeof(SettlementPresenter).GetField("_scoreStartedAt", flags)!;
                var entranceStart = typeof(SettlementPresenter).GetField("_settlementEntranceAt", flags)!;
                var renderScores = typeof(SettlementPresenter).GetMethod("RenderAnimatedScores", flags)!;
                var renderEntrance = typeof(SettlementPresenter).GetMethod("RenderSettlementEntrance", flags)!;
                var beginEntrance = typeof(SettlementPresenter).GetMethod("BeginSettlementEntrance", flags)!;
                var finishEntrance = typeof(SettlementPresenter).GetMethod("FinishSettlementEntrance", flags)!;
                var deadlineField = typeof(SettlementPresenter).GetField("_continueAt", flags)!;
                double deadline = (double)deadlineField.GetValue(presenter)!;
                Assert.IsFalse(double.IsInfinity(deadline), "The real continuation deadline must be finite.");
                string directory = TestScreenshotHelper.GetScreenshotDirectory();
                QualitySettings.vSyncCount = 0;
                foreach (int fps in new[] { 30, 60 })
                {
                    Application.targetFrameRate = fps;
                    foreach (int milliseconds in new[] { 0, 120, 280, 460, 640 })
                    {
                        foreach (var viewport in new[] { (Width: 1280, Height: 720), (Width: 1600, Height: 600) })
                        {
                            // Each timestamp samples a fresh entrance; once the real
                            // animation completes it deliberately releases its panel.
                            finishEntrance.Invoke(presenter, null);
                            beginEntrance.Invoke(presenter, null);
                            double now = Time.realtimeSinceStartupAsDouble;
                            scoreStart.SetValue(presenter, now - milliseconds / 1000.0);
                            entranceStart.SetValue(presenter, now - milliseconds / 1000.0);
                            renderEntrance.Invoke(presenter, null); renderScores.Invoke(presenter, null);
                            var panelGroup = presenter.RoundInfoText!.transform.parent.GetComponent<CanvasGroup>();
                            Assert.IsNotNull(panelGroup);
                            if (milliseconds == 0) Assert.That(panelGroup.alpha, Is.LessThan(.1f));
                            if (milliseconds == 120) Assert.That(panelGroup.alpha, Is.InRange(.1f, .4f));
                            if (milliseconds >= 280) Assert.That(panelGroup.alpha, Is.EqualTo(1f).Within(.001f));
                            string text = presenter.NewScoresText!.text;
                            StringAssert.Contains("(+3000)", text);
                            var match = System.Text.RegularExpressions.Regex.Match(text, @"席位3: (\d+)点");
                            Assert.IsTrue(match.Success);
                            long value = long.Parse(match.Groups[1].Value, System.Globalization.CultureInfo.InvariantCulture);
                            if (milliseconds <= 280) Assert.That(value, Is.InRange(24000, 24100));
                            if (milliseconds == 460) Assert.That(value, Is.InRange(25000, 26000));
                            if (milliseconds == 640) Assert.AreEqual(27000, value);
                            StringAssert.Contains("席位0 -> 席位3: 1000点", presenter.PaymentsText!.text);
                            string path = Path.Combine(directory, $"r7-settlement-{fps}-{viewport.Width}x{viewport.Height}-{milliseconds}.png");
                            V3TableIntegrationPlayModeTests.CaptureViewportToPng(canvas, viewport.Width, viewport.Height, path);
                            Assert.Greater(new FileInfo(path).Length, 1000);
                        }
                    }
                }
                Assert.AreEqual(deadline, (double)deadlineField.GetValue(presenter)!, "Visual sampling must not restart the countdown.");
                Assert.AreEqual(0, nav.Continuations, "Visual sampling must not submit a continuation.");
                foreach (int fps in new[] { 30, 60 })
                {
                    Application.targetFrameRate = fps;
                    var times = new List<double>();
                    for (int frame = 0; frame < 12; frame++)
                    {
                        yield return null;
                        times.Add(Time.realtimeSinceStartupAsDouble);
                    }
                    for (int frame = 1; frame < times.Count; frame++)
                        Assert.Greater(times[frame], times[frame - 1], "Natural frame timestamps must advance.");
                    Debug.Log($"[R12_NATURAL_FRAMES] target={fps} timestamps={string.Join(",", times.Select(t => t.ToString("F6", System.Globalization.CultureInfo.InvariantCulture)))}");
                    StringAssert.Contains("席位3: 27000点 (+3000)", presenter.NewScoresText!.text);
                    Assert.AreEqual(0, nav.Continuations);
                }
                foreach (var viewport in new[] { (Width: 1280, Height: 720), (Width: 1600, Height: 600) })
                {
                    var clickNav = new RecordingLiteMatchNavigation(false) { HoldPreparation = true };
                    presenter.Initialize(clickNav);
                    presenter.UpdateSessionState(CreateLiteState(1, "sample_session", snapshot));
                    UiInputLifecycle.Instance.OnResume(); UiInputLifecycle.Instance.OnFocusGained();
                    var button = canvas.GetComponentsInChildren<UnityEngine.UI.Button>(true)
                        .Single(item => item.name == "LocalLiteRestartButton");
                    Assert.IsTrue(button.gameObject.activeInHierarchy && button.interactable);
                    var label = button.GetComponentInChildren<UnityEngine.UI.Text>(true);
                    if (label != null && label.gameObject.activeInHierarchy) Assert.AreEqual("确定", label.text);
                    V3TableIntegrationPlayModeTests.CaptureViewportToPng(canvas, viewport.Width, viewport.Height,
                        Path.Combine(directory, $"r12-click-{viewport.Width}x{viewport.Height}.png"), camera => {
                    var position = RectTransformUtility.WorldToScreenPoint(camera, button.GetComponent<RectTransform>().position);
                    var pointer = new PointerEventData(EventSystem.current) { position = position, button = PointerEventData.InputButton.Left };
                    var hits = new List<RaycastResult>(); EventSystem.current.RaycastAll(pointer, hits);
                    Assert.IsNotEmpty(hits, "The continue control must be reached by EventSystem raycasting.");
                    Assert.IsTrue(hits[0].gameObject == button.gameObject || hits[0].gameObject.transform.IsChildOf(button.transform),
                        $"The continue control must receive the first hit at {viewport.Width}x{viewport.Height}, got {hits[0].gameObject.name}.");
                    deadlineField.SetValue(presenter, Time.realtimeSinceStartupAsDouble - .001);
                    ExecuteEvents.ExecuteHierarchy(hits[0].gameObject, pointer, ExecuteEvents.pointerDownHandler);
                    ExecuteEvents.ExecuteHierarchy(hits[0].gameObject, pointer, ExecuteEvents.pointerUpHandler);
                    ExecuteEvents.ExecuteHierarchy(hits[0].gameObject, pointer, ExecuteEvents.pointerClickHandler);
                    typeof(SettlementPresenter).GetMethod("Update", flags)!.Invoke(presenter, null);
                    Assert.AreEqual(1, clickNav.Preparations, "Click and expiry in the same frame must prepare only once.");
                    var dialog = canvas.GetComponentInChildren<LocalLiteOpeningPreparationDialog>();
                    Assert.IsNotNull(dialog);
                    var ready = (Action)typeof(LocalLiteOpeningPreparationDialog).GetField("_onReady", flags)!.GetValue(dialog);
                    ready(); ready();
                    Assert.AreEqual(1, clickNav.Continuations, "Duplicate callback must not submit twice.");
                    UnityEngine.Object.DestroyImmediate(dialog.gameObject);
                    });
                }
                var reduced = new RecordingLiteMatchNavigation(false) { DisplayedScores = new long[] { 25000, 25000, 25000, 24000 }, AnimateScores = false };
                presenter.Initialize(reduced);
                presenter.UpdateSessionState(CreateLiteState(1, "sample_session", snapshot));
                StringAssert.Contains("席位3: 27000点 (+3000)", presenter.NewScoresText!.text);
                Assert.AreEqual(0, reduced.Continuations, "Reduced motion must not submit a continuation.");
            }
            finally
            {
                Application.targetFrameRate = previousRate;
                QualitySettings.vSyncCount = previousVsync;
                LocalLiteRunContext.ResetForTest();
            }
        }

        [UnityTest]
        public IEnumerator LiteMatch_DisplayedScoresRollToAuthoritativeResultOnce()
        {
            var canvas = new GameObject("LiteScoreCanvas", typeof(Canvas));
            var back = new GameObject("Back", typeof(RectTransform), typeof(UnityEngine.UI.Image), typeof(UnityEngine.UI.Button));
            back.transform.SetParent(canvas.transform, false);
            var presenter = canvas.AddComponent<SettlementPresenter>();
            var panel = new GameObject("RoundSettlementPanel", typeof(RectTransform), typeof(UnityEngine.UI.Image));
            panel.transform.SetParent(canvas.transform, false);
            var info = new GameObject("RoundInfo").AddComponent<TMPro.TextMeshProUGUI>();
            info.transform.SetParent(panel.transform, false);
            var scoreText = new GameObject("Scores").AddComponent<TMPro.TextMeshProUGUI>();
            scoreText.transform.SetParent(panel.transform, false);
            var navigation = new RecordingLiteMatchNavigation(false) { DisplayedScores = new long[] { 25000, 25000, 25000, 25000 } };
            LocalLiteRunContext.Initialize(Path.Combine(Application.temporaryCachePath,
                "lite-score-roll-" + Guid.NewGuid().ToString("N")), "test", "test", "test");
            try
            {
                presenter.Configure(roundInfoText: info, newScoresText: scoreText, backButton: back.GetComponent<UnityEngine.UI.Button>());
                presenter.Initialize(navigation);
                yield return null;
                var snapshot = new PublicSnapshot { RoundId = "score_round", View = new PublicMatchView
                    { SettlementRoundId = "score_round", Board = new PublicBoardView { DealerSeat = 2, Honba = 1, RiichiSticks = 2 } } };
                var settled = new ScoreSettled();
                settled.NewScores.Add(new ScoreView { Seat = 0, Score = 28000 });
                settled.NewScores.Add(new ScoreView { Seat = 1, Score = 24000 });
                settled.NewScores.Add(new ScoreView { Seat = 2, Score = 24000 });
                settled.NewScores.Add(new ScoreView { Seat = 3, Score = 24000 });
                snapshot.View.SettlementEvents.Add(new PublicEventEnvelope { ScoreSettled = settled });
                var state = CreateLiteState(1, "score_session", snapshot);
                presenter.UpdateSessionState(state);
                Assert.IsNull(navigation.DisplayedScores, "Score bridge was not consumed.");
                Assert.AreEqual("RoundSettlementPanel", info.transform.parent.name);
                Assert.AreSame(panel.transform, info.transform.parent);
                Assert.AreSame(info, presenter.RoundInfoText);
                Assert.IsInstanceOf<RectTransform>(info.transform.parent);
                var fromField = typeof(SettlementPresenter).GetField("_scoreFrom", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic);
                Assert.IsNotNull(fromField!.GetValue(presenter), "Consumed score bridge did not initialize the animation start.");
                var motionField = typeof(SettlementPresenter).GetField("_scoreMotion", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic);
                Assert.AreEqual(true, motionField!.GetValue(presenter), "Score motion was unexpectedly disabled.");
                var group = panel.GetComponent<CanvasGroup>();
                Assert.IsNotNull(group);
                Assert.That(group.alpha, Is.LessThan(.1f));
                StringAssert.Contains("1本场 | 供托2", info.text);
                StringAssert.Contains("席位0: 25000点 (+3000)", scoreText.text);
                StringAssert.Contains("席位2: 25000点 (-1000) 庄", scoreText.text);
                yield return new WaitForSecondsRealtime(.43f);
                Assert.That(group.alpha, Is.EqualTo(1f).Within(.001f));
                presenter.UpdateSessionState(state);
                Assert.That(scoreText.text, Does.Not.Contain("席位0: 25000点"));
                Assert.That(scoreText.text, Does.Not.Contain("席位0: 28000点"));
                yield return new WaitForSecondsRealtime(.3f);
                StringAssert.Contains("席位0: 28000点 (+3000)", scoreText.text);
                StringAssert.Contains("席位1: 24000点 (-1000)", scoreText.text);
                presenter.UpdateSessionState(state);
                StringAssert.Contains("席位0: 28000点 (+3000)", scoreText.text);
            }
            finally
            {
                UnityEngine.Object.Destroy(canvas);
                LocalLiteRunContext.ResetForTest();
            }
        }

        [UnityTest]
        public IEnumerator LiteMatch_NewRoundInvalidatesOldPreparationAndStartsNewCountdown()
        {
            var canvas = new GameObject("LiteSettlementCanvas", typeof(Canvas));
            var back = new GameObject("Back", typeof(RectTransform), typeof(UnityEngine.UI.Image), typeof(UnityEngine.UI.Button));
            back.transform.SetParent(canvas.transform, false);
            var presenter = canvas.AddComponent<SettlementPresenter>();
            var title = new GameObject("Title").AddComponent<TMPro.TextMeshProUGUI>();
            title.transform.SetParent(canvas.transform, false);
            var navigation = new RecordingLiteMatchNavigation(false) { HoldPreparation = true };
            LocalLiteRunContext.Initialize(Path.Combine(Application.temporaryCachePath,
                "lite-new-round-" + Guid.NewGuid().ToString("N")), "test", "test", "test");
            try
            {
                presenter.Configure(titleText: title, backButton: back.GetComponent<UnityEngine.UI.Button>());
                presenter.Initialize(navigation);
                yield return null;
                var snapshot = new PublicSnapshot { RoundId = "round_a", View = new PublicMatchView { SettlementRoundId = "round_a" } };
                snapshot.View.SettlementEvents.Add(new PublicEventEnvelope { DrawGame = new DrawGame { Reason = "FOUR_WINDS" } });
                presenter.UpdateSessionState(CreateLiteState(1, "session_a", snapshot));
                UiInputLifecycle.Instance.OnResume();
                UiInputLifecycle.Instance.OnFocusGained();
                var button = canvas.transform.Find("LocalLiteRestartButton");
                ExecuteEvents.Execute(button.gameObject, new BaseEventData(EventSystem.current), ExecuteEvents.submitHandler);
                var dialog = canvas.GetComponentInChildren<LocalLiteOpeningPreparationDialog>();
                Assert.IsNotNull(dialog);
                var callback = (Action)typeof(LocalLiteOpeningPreparationDialog)
                    .GetField("_onReady", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!.GetValue(dialog);
                snapshot.RoundId = "round_b";
                snapshot.View.SettlementRoundId = "round_b";
                presenter.UpdateSessionState(CreateLiteState(1, "session_a", snapshot));
                callback();
                yield return null;
                Assert.AreEqual(0, navigation.Continuations);
                Assert.IsNull(canvas.GetComponentInChildren<LocalLiteOpeningPreparationDialog>());
                StringAssert.Contains("秒后开始下局", title.text);
                Assert.IsTrue(button.gameObject.activeSelf);
            }
            finally
            {
                UnityEngine.Object.Destroy(canvas);
                LocalLiteRunContext.ResetForTest();
            }
        }

        [UnityTest]
        public IEnumerator LiteMatch_LateFinishInvalidatesPreparationCallback()
        {
            var canvas = new GameObject("LiteSettlementCanvas", typeof(Canvas));
            var buttonObject = new GameObject("Back", typeof(RectTransform), typeof(UnityEngine.UI.Image), typeof(UnityEngine.UI.Button));
            buttonObject.transform.SetParent(canvas.transform, false);
            var presenter = canvas.AddComponent<SettlementPresenter>();
            var title = new GameObject("Title").AddComponent<TMPro.TextMeshProUGUI>();
            title.transform.SetParent(canvas.transform, false);
            var navigation = new RecordingLiteMatchNavigation(false) { HoldPreparation = true };
            LocalLiteRunContext.Initialize(Path.Combine(Application.temporaryCachePath,
                "lite-late-finish-" + Guid.NewGuid().ToString("N")), "test", "test", "test");
            try
            {
                presenter.Configure(titleText: title, backButton: buttonObject.GetComponent<UnityEngine.UI.Button>());
                presenter.Initialize(navigation);
                yield return null;
                var snapshot = new PublicSnapshot { RoundId = "round_late", View = new PublicMatchView { SettlementRoundId = "round_late" } };
                snapshot.View.SettlementEvents.Add(new PublicEventEnvelope { DrawGame = new DrawGame { Reason = "FOUR_WINDS" } });
                var state = CreateLiteState(1, "session_late", snapshot);
                presenter.UpdateSessionState(state);
                UiInputLifecycle.Instance.OnResume();
                UiInputLifecycle.Instance.OnFocusGained();
                var button = canvas.transform.Find("LocalLiteRestartButton");
                ExecuteEvents.Execute(button.gameObject, new BaseEventData(EventSystem.current), ExecuteEvents.submitHandler);
                Assert.AreEqual(1, navigation.Preparations);
                var dialog = canvas.GetComponentInChildren<LocalLiteOpeningPreparationDialog>();
                Assert.IsNotNull(dialog);
                var callback = (Action)typeof(LocalLiteOpeningPreparationDialog)
                    .GetField("_onReady", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!.GetValue(dialog);
                snapshot.View.Session = new PublicSessionSummary { Finished = true, FinishReason = "ROUND_LIMIT" };
                var finishedState = CreateLiteState(2, "session_late", snapshot);
                presenter.UpdateSessionState(finishedState);
                // A late pre-terminal projection cannot make this round playable again.
                presenter.UpdateSessionState(state);
                callback();
                yield return null;
                Assert.AreEqual(0, navigation.Continuations);
                Assert.IsFalse(button.gameObject.activeSelf);
                Assert.IsNull(canvas.GetComponentInChildren<LocalLiteOpeningPreparationDialog>());
            }
            finally
            {
                UnityEngine.Object.Destroy(canvas);
                LocalLiteRunContext.ResetForTest();
            }
        }

        private IEnumerator RunLiteMatchSettlement(bool confirm, bool finished, bool fourWinds = false)
        {
            var canvas = new GameObject("LiteSettlementCanvas", typeof(Canvas));
            var buttonObject = new GameObject("LiteSettlementBack", typeof(RectTransform),
                typeof(UnityEngine.UI.Image), typeof(UnityEngine.UI.Button));
            buttonObject.transform.SetParent(canvas.transform, false);
            var presenter = canvas.AddComponent<SettlementPresenter>();
            var titleObject = new GameObject("LiteSettlementTitle");
            titleObject.transform.SetParent(canvas.transform, false);
            var title = titleObject.AddComponent<TMPro.TextMeshProUGUI>();
            var navigation = new RecordingLiteMatchNavigation(finished);
            LocalLiteRunContext.Initialize(Path.Combine(Application.temporaryCachePath,
                "lite-settlement-" + Guid.NewGuid().ToString("N")), "test", "test", "test");
            try
            {
                presenter.Configure(titleText: title, backButton: buttonObject.GetComponent<UnityEngine.UI.Button>());
                presenter.Initialize(navigation);
                yield return null;

                const string roundId = "round_lite_settlement";
                var snapshot = new PublicSnapshot
                {
                    RoundId = roundId,
                    View = new PublicMatchView { SettlementRoundId = roundId }
                };
                snapshot.View.SettlementEvents.Add(fourWinds
                    ? new PublicEventEnvelope { DrawGame = new DrawGame { Reason = "FOUR_WINDS" } }
                    : new PublicEventEnvelope { TsumoWin = new TsumoWin { Player = 3, Han = 2, Fu = 30, Score = 2000 } });
                var state = CreateLiteState(1, "lite_settlement_session", snapshot);
                double displayedAt = Time.realtimeSinceStartupAsDouble;
                presenter.UpdateSessionState(state);
                if (fourWinds) StringAssert.Contains("四风连打", title.text);
                string initialTitle = title.text;
                if (finished) StringAssert.DoesNotContain("秒后开始下局", initialTitle);
                else StringAssert.Contains("秒后开始下局", initialTitle);

                Transform confirmButton = canvas.transform.Find("LocalLiteRestartButton");
                Assert.IsNotNull(confirmButton);
                Assert.AreEqual(!finished, confirmButton.gameObject.activeSelf);
                if (confirm)
                {
                    UiInputLifecycle.Instance.OnResume();
                    UiInputLifecycle.Instance.OnFocusGained();
                    ExecuteEvents.Execute(confirmButton.gameObject, new BaseEventData(EventSystem.current), ExecuteEvents.submitHandler);
                    Assert.AreEqual(1, navigation.Preparations, "Confirmation should immediately enter the next opening.");
                }
                else if (!finished)
                {
                    yield return new WaitForSecondsRealtime(1f);
                    Assert.AreEqual(0, navigation.Preparations);
                    // A repeated projection of the same round mustn't restart the countdown.
                    presenter.UpdateSessionState(state);
                    Assert.AreNotEqual(initialTitle, title.text, "Repeated projection must show the elapsed countdown.");
                    StringAssert.Contains("秒后开始下局", title.text);
                }

                double duration = fourWinds ? 1.5 : 5;
                while (Time.realtimeSinceStartupAsDouble < displayedAt + duration + 0.5) yield return null;
                Assert.AreEqual(finished ? 0 : 1, navigation.Preparations);
                Assert.AreEqual(finished ? 0 : 1, navigation.Continuations);
                if (!confirm && !finished)
                    Assert.That(navigation.PreparedAt - displayedAt, Is.InRange(duration - 0.01, duration + 0.45));
            }
            finally
            {
                UnityEngine.Object.Destroy(canvas);
                LocalLiteRunContext.ResetForTest();
            }
        }

        private sealed class RecordingLiteMatchNavigation : IAppNavigation, ILocalLiteNavigation,
            ILocalLitePreparationNavigation, ILocalLiteMatchNavigation, ILocalLiteDisplayedScoreBridge,
            ILocalLiteContinuationReconciliation
        {
            public RecordingLiteMatchNavigation(bool finished, string finishReason = "") => CurrentMatchProgress =
                new LocalLiteMatchProgress(1, 1, 0, new long[] { 25000, 24000, 24000, 27000 },
                    finished, finished ? new[] { 3, 0, 1, 2 } : Array.Empty<int>(), finishReason: finishReason);

            public LocalLiteMatchProgress CurrentMatchProgress { get; set; }
            public int Preparations { get; private set; }
            public bool HoldPreparation { get; set; }
            public TaskCompletionSource<LocalGameStartResult>? PendingContinuation { get; set; }
            public LocalLiteContinuationEvidence ContinuationEvidence { get; set; }
            public LocalLiteContinuationEvidence CheckContinuation(string settledRoundId, string sessionId, string roomId, string scopeId, string accountId,
                ulong ownerEpoch, ulong bindingEpoch, ulong connectionEpoch) =>
                ContinuationEvidence;
            public IReadOnlyList<long>? DisplayedScores { get; set; }
            public bool AnimateScores { get; set; } = true;
            public void CaptureDisplayedScores(string sessionId, string roomId, string roundId, string scopeId, long generation,
                ulong ownerEpoch, ulong bindingEpoch, ulong connectionEpoch,
                IReadOnlyList<long> scores, bool animate) { }
            public bool TryTakeDisplayedScores(string sessionId, string roomId, string roundId, string scopeId, long generation,
                ulong ownerEpoch, ulong bindingEpoch, ulong connectionEpoch,
                out IReadOnlyList<long> scores, out bool animate)
            {
                scores = DisplayedScores ?? Array.Empty<long>();
                animate = AnimateScores;
                bool found = DisplayedScores != null;
                DisplayedScores = null;
                return found;
            }
            public int Continuations { get; private set; }
            public double PreparedAt { get; private set; }
            public bool IsLocalGameStartAvailable => true;
            public void OpenLobby() { }
            public void BackToMenu() { }
            public void RequestQuit() { }
            public bool TryOpenLocalMatchSettlement(string roundId) => throw new NotSupportedException();
            public Task<bool> ReturnToMenuLiteAsync() => Task.FromResult(true);
            public Task<LocalGameStartResult> StartLocalGameAsync() => throw new NotSupportedException();
            public Task<LocalGameStartResult> StartLocalGameAsync(string? scenarioId) => throw new NotSupportedException();
            public Task<LocalGameStartResult> StartLocalGameAsync(string? scenarioId, string characterId) => throw new NotSupportedException();
            public Task<LocalGameStartResult> RestartLocalGameAsync() => throw new NotSupportedException();
            public Task<LocalGameStartResult> StartPreparedLocalGameAsync(string? scenarioId, string characterId,
                ILocalLiteOpeningPreparation preparation) => throw new NotSupportedException();
            public Task<LocalGameStartResult> RestartPreparedLocalGameAsync(ILocalLiteOpeningPreparation preparation) =>
                throw new NotSupportedException();
            public Task<LocalGameStartResult> StartPreparedLocalMatchAsync(Mahjong.Domain.MatchLength length,
                string characterId, ILocalLiteOpeningPreparation preparation, Mahjong.Domain.Cheat.SeatCharacters? characters = null) => throw new NotSupportedException();

            public ILocalLiteOpeningPreparation BeginOpeningPreparation()
            {
                Preparations++;
                PreparedAt = Time.realtimeSinceStartupAsDouble;
                return new ConfirmedOpening(HoldPreparation);
            }

            public Task<LocalGameStartResult> ContinuePreparedLocalMatchAsync(ILocalLiteOpeningPreparation preparation)
            {
                Continuations++;
                return PendingContinuation?.Task ?? Task.FromResult(LocalGameStartResult.Started());
            }

            private sealed class ConfirmedOpening : ILocalLiteOpeningPreparation
            {
                private readonly bool _hold;
                public ConfirmedOpening(bool hold) => _hold = hold;
                public long RemainingMilliseconds => _hold ? 10000 : 0;
                public int ReadyCount => _hold ? 0 : 4;
                public bool CanFinalize => !_hold;
                public bool SubmitOwn(Mahjong.Domain.Stacking.ShuffleTarget? target, bool seeThrough) => true;
            }
        }

        [UnityTest]
        public IEnumerator SettlementView_RoundSettlement_TsumoWin_RendersCorrectly()
        {
            var root = AppRoot.EnsureInitialized(new AppConfig());
            yield return LoadSceneAsync(root, SceneId.Settlement);

            var presenter = UnityEngine.Object.FindFirstObjectByType<SettlementPresenter>();
            Assert.IsNotNull(presenter, "SettlementPresenter must exist in Settlement scene.");

            var canvas = UnityEngine.Object.FindFirstObjectByType<Canvas>();
            Assert.IsNotNull(canvas);
            WireSettlementUi(presenter, canvas);

            var snapshot = new PublicSnapshot
            {
                SessionId = "sess_tsumo_1",
                RoundId = "round_E1_0",
                View = new PublicMatchView
                {
                    SettlementRoundId = "round_E1_0"
                }
            };

            var tsumoEnv = new PublicEventEnvelope
            {
                TsumoWin = new TsumoWin
                {
                    Player = 0,
                    WinTileId = 5,
                    Han = 3,
                    Fu = 30,
                    Score = 3900
                }
            };
            tsumoEnv.TsumoWin.Yaku.Add(new YakuView { Code = "TANYAO", Han = 1 });
            tsumoEnv.TsumoWin.Yaku.Add(new YakuView { Code = "PINFU", Han = 1 });
            tsumoEnv.TsumoWin.Yaku.Add(new YakuView { Code = "MENZEN_TSUMO", Han = 1 });
            snapshot.View.SettlementEvents.Add(tsumoEnv);

            var scoreEnv = new PublicEventEnvelope { ScoreSettled = new ScoreSettled() };
            scoreEnv.ScoreSettled.Payments.Add(new PaymentView { FromSeat = 1, ToSeat = 0, Amount = 1300 });
            scoreEnv.ScoreSettled.Payments.Add(new PaymentView { FromSeat = 2, ToSeat = 0, Amount = 1300 });
            scoreEnv.ScoreSettled.Payments.Add(new PaymentView { FromSeat = 3, ToSeat = 0, Amount = 1300 });
            scoreEnv.ScoreSettled.NewScores.Add(new ScoreView { Seat = 0, Score = 28900 });
            scoreEnv.ScoreSettled.NewScores.Add(new ScoreView { Seat = 1, Score = 23700 });
            scoreEnv.ScoreSettled.NewScores.Add(new ScoreView { Seat = 2, Score = 23700 });
            scoreEnv.ScoreSettled.NewScores.Add(new ScoreView { Seat = 3, Score = 23700 });
            snapshot.View.SettlementEvents.Add(scoreEnv);

            var binding = CreateBinding("sess_tsumo_1", "room_tsumo");
            var state = new SessionViewState(
                generation: 1,
                state: TableConnectionState.Ready,
                binding: binding,
                playerSnapshot: null,
                publicSnapshot: snapshot,
                roomSnapshot: null,
                pendingCommands: null,
                lastError: null
            );

            presenter.UpdateSessionState(state);
            yield return null;
            Canvas.ForceUpdateCanvases();

            StringAssert.Contains("自摸", presenter.RoundInfoText?.text);
            StringAssert.Contains("胜者席位: 0", presenter.WinSummaryText?.text);
            StringAssert.Contains("3900点", presenter.WinSummaryText?.text);
            StringAssert.Contains("断幺九", presenter.YakuListText?.text);
            StringAssert.Contains("平和", presenter.YakuListText?.text);
            StringAssert.Contains("门前清自摸和", presenter.YakuListText?.text);
            StringAssert.Contains("席位1 -> 席位0: 1300点", presenter.PaymentsText?.text);
            StringAssert.Contains("席位0: 28900点", presenter.NewScoresText?.text);

            // Capture Screenshot 02
            TestScreenshotHelper.CaptureFrame("02_round_settlement_tsumo.png");
            string shotPath = Path.Combine(TestScreenshotHelper.GetScreenshotDirectory(), "02_round_settlement_tsumo.png");
            Assert.IsTrue(File.Exists(shotPath), "Screenshot 02 must exist.");
            Assert.Greater(new FileInfo(shotPath).Length, 1000, "Screenshot 02 must be > 1KB.");
        }

        [UnityTest]
        public IEnumerator SettlementView_MatchRankings_Final_RendersCorrectly()
        {
            var root = AppRoot.EnsureInitialized(new AppConfig());
            yield return LoadSceneAsync(root, SceneId.Settlement);

            var presenter = UnityEngine.Object.FindFirstObjectByType<SettlementPresenter>();
            Assert.IsNotNull(presenter);

            var canvas = UnityEngine.Object.FindFirstObjectByType<Canvas>();
            Assert.IsNotNull(canvas);
            WireSettlementUi(presenter, canvas);

            var snapshot = new PublicSnapshot
            {
                SessionId = "sess_final_1",
                View = new PublicMatchView
                {
                    Session = new PublicSessionSummary
                    {
                        Finished = true,
                        FinishReason = "ROUND_LIMIT"
                    }
                }
            };
            snapshot.View.Session.Rankings.AddRange(new int[] { 2, 0, 1, 3 });
            snapshot.View.Session.FinalScores.Add(new ScoreView { Seat = 0, Score = 32000 });
            snapshot.View.Session.FinalScores.Add(new ScoreView { Seat = 1, Score = 15000 });
            snapshot.View.Session.FinalScores.Add(new ScoreView { Seat = 2, Score = 41000 });
            snapshot.View.Session.FinalScores.Add(new ScoreView { Seat = 3, Score = 12000 });

            var binding = CreateBinding("sess_final_1", "room_final");
            var state = new SessionViewState(
                generation: 1,
                state: TableConnectionState.Ready,
                binding: binding,
                playerSnapshot: null,
                publicSnapshot: snapshot,
                roomSnapshot: null,
                pendingCommands: null,
                lastError: null
            );

            presenter.UpdateSessionState(state);
            yield return null;
            Canvas.ForceUpdateCanvases();

            Assert.IsTrue(presenter.MatchSummaryRoot?.activeSelf ?? false, "Match summary root must be active on match finish.");
            StringAssert.Contains("第1位: 席位2 (41000点)", presenter.MatchRankingsText?.text);
            StringAssert.Contains("第2位: 席位0 (32000点)", presenter.MatchRankingsText?.text);
            StringAssert.Contains("第3位: 席位1 (15000点)", presenter.MatchRankingsText?.text);
            StringAssert.Contains("第4位: 席位3 (12000点)", presenter.MatchRankingsText?.text);

            // Capture Screenshot 03
            TestScreenshotHelper.CaptureFrame("03_match_rankings_final.png");
            string shotPath = Path.Combine(TestScreenshotHelper.GetScreenshotDirectory(), "03_match_rankings_final.png");
            Assert.IsTrue(File.Exists(shotPath), "Screenshot 03 must exist.");
            Assert.Greater(new FileInfo(shotPath).Length, 1000, "Screenshot 03 must be > 1KB.");
        }

        [UnityTest]
        public IEnumerator SettlementView_PrivateLedger_Authorized_RendersCorrectly()
        {
            var root = AppRoot.EnsureInitialized(new AppConfig());
            yield return LoadSceneAsync(root, SceneId.Settlement);

            var presenter = UnityEngine.Object.FindFirstObjectByType<SettlementPresenter>();
            Assert.IsNotNull(presenter);

            var canvas = UnityEngine.Object.FindFirstObjectByType<Canvas>();
            Assert.IsNotNull(canvas);
            WireSettlementUi(presenter, canvas);

            var playerSnap = new PlayerSnapshot
            {
                SessionId = "sess_player_auth",
                RoundId = "round_E1_0",
                PrivateView = new PlayerPrivateView
                {
                    Seat = 0,
                    Cheat = new PrivateCheatView
                    {
                        CheatPoints = 500
                    }
                }
            };
            playerSnap.PrivateView.Cheat.LedgerEntries.Add(new CheatEntryView
            {
                EntryId = "e1",
                Amount = -100,
                BalanceAfter = 400,
                ReasonCode = "TILE_MARK"
            });
            playerSnap.PrivateView.Cheat.LedgerEntries.Add(new CheatEntryView
            {
                EntryId = "e2",
                Amount = -200,
                BalanceAfter = 200,
                ReasonCode = "BEAM_SWAP"
            });

            // Player role + seat 0 + session match = Authorized
            var binding = CreateBinding("sess_player_auth", "room_cheat", ProtocolRole.Player, 0);
            var state = new SessionViewState(
                generation: 1,
                state: TableConnectionState.Ready,
                binding: binding,
                playerSnapshot: playerSnap,
                publicSnapshot: null,
                roomSnapshot: null,
                pendingCommands: null,
                lastError: null
            );

            presenter.UpdateSessionState(state);
            yield return null;
            Canvas.ForceUpdateCanvases();

            Assert.IsTrue(presenter.PrivateLedger?.IsVisible ?? false, "Ledger must be visible for authorized player.");
            StringAssert.Contains("500", presenter.PrivateLedger?.BalanceText?.text);
            StringAssert.Contains("落汗", presenter.PrivateLedger?.EntriesText?.text);
            StringAssert.Contains("移花接木", presenter.PrivateLedger?.EntriesText?.text);
            Assert.IsFalse(presenter.PrivateLedger?.LocalGameTag?.gameObject.activeSelf ?? true, "LocalGameTag must not be shown when origin is not proven local.");

            // Capture Screenshot 04
            TestScreenshotHelper.CaptureFrame("04_private_ledger_authorized.png");
            string shotPath = Path.Combine(TestScreenshotHelper.GetScreenshotDirectory(), "04_private_ledger_authorized.png");
            Assert.IsTrue(File.Exists(shotPath), "Screenshot 04 must exist.");
            Assert.Greater(new FileInfo(shotPath).Length, 1000, "Screenshot 04 must be > 1KB.");
        }

        [UnityTest]
        public IEnumerator SettlementView_PrivateLedger_ClearedOnSpectator()
        {
            var root = AppRoot.EnsureInitialized(new AppConfig());
            yield return LoadSceneAsync(root, SceneId.Settlement);

            var presenter = UnityEngine.Object.FindFirstObjectByType<SettlementPresenter>();
            Assert.IsNotNull(presenter);

            var canvas = UnityEngine.Object.FindFirstObjectByType<Canvas>();
            Assert.IsNotNull(canvas);
            WireSettlementUi(presenter, canvas);

            var playerSnap = new PlayerSnapshot
            {
                SessionId = "sess_player_auth",
                RoundId = "round_E1_0",
                PrivateView = new PlayerPrivateView
                {
                    Seat = 0,
                    Cheat = new PrivateCheatView
                    {
                        CheatPoints = 500
                    }
                }
            };
            playerSnap.PrivateView.Cheat.LedgerEntries.Add(new CheatEntryView
            {
                EntryId = "e1",
                Amount = -100,
                BalanceAfter = 400,
                ReasonCode = "TILE_MARK"
            });

            // 1. First feed authorized player state -> must show ledger
            var bindingAuth = CreateBinding("sess_player_auth", "room_cheat", ProtocolRole.Player, 0);
            var authState = new SessionViewState(
                generation: 1,
                state: TableConnectionState.Ready,
                binding: bindingAuth,
                playerSnapshot: playerSnap,
                publicSnapshot: null,
                roomSnapshot: null,
                pendingCommands: null,
                lastError: null
            );

            presenter.UpdateSessionState(authState);
            yield return null;
            Canvas.ForceUpdateCanvases();

            Assert.IsTrue(presenter.PrivateLedger?.IsVisible ?? false, "Precondition: Ledger must first be visible when authorized.");
            StringAssert.Contains("500", presenter.PrivateLedger?.BalanceText?.text);

            // 2. Spectator role -> Unauthorized -> Private ledger must be hidden and cleared on the SAME component
            var bindingSpectator = CreateBinding("sess_player_auth", "room_cheat", ProtocolRole.Spectator, -1);
            var spectatorState = new SessionViewState(
                generation: 2,
                state: TableConnectionState.Ready,
                binding: bindingSpectator,
                playerSnapshot: playerSnap,
                publicSnapshot: null,
                roomSnapshot: null,
                pendingCommands: null,
                lastError: null
            );

            presenter.UpdateSessionState(spectatorState);
            yield return null;
            Canvas.ForceUpdateCanvases();

            Assert.IsFalse(presenter.PrivateLedger?.IsVisible ?? true, "Ledger must be HIDDEN for spectator.");
            Assert.IsEmpty(presenter.PrivateLedger?.BalanceText?.text ?? string.Empty, "Balance must be cleared.");
            Assert.IsEmpty(presenter.PrivateLedger?.EntriesText?.text ?? string.Empty, "Entries must be cleared.");

            // Capture Screenshot 05
            TestScreenshotHelper.CaptureFrame("05_private_ledger_cleared_spectator.png");
            string shotPath = Path.Combine(TestScreenshotHelper.GetScreenshotDirectory(), "05_private_ledger_cleared_spectator.png");
            Assert.IsTrue(File.Exists(shotPath), "Screenshot 05 must exist.");
            Assert.Greater(new FileInfo(shotPath).Length, 1000, "Screenshot 05 must be > 1KB.");
        }

        [UnityTest]
        public IEnumerator SettlementView_BackButton_RoutesToMenu()
        {
            var root = AppRoot.EnsureInitialized(new AppConfig());
            yield return LoadSceneAsync(root, SceneId.Settlement);

            var presenter = UnityEngine.Object.FindFirstObjectByType<SettlementPresenter>();
            Assert.IsNotNull(presenter);
            Assert.IsNotNull(presenter!.BackButton, "BackButton must be wired.");

            presenter.BackButton!.onClick.Invoke();
            yield return null;

            float timeout = 3f;
            while (root.Router.CurrentScene != SceneId.Menu && timeout > 0f)
            {
                timeout -= Time.deltaTime;
                yield return null;
            }

            Assert.AreEqual(SceneId.Menu, root.Router.CurrentScene, "Back button must navigate back to Menu.");
        }

        [UnityTest]
        public IEnumerator SettlementView_MultiAspect_And_SafeArea_Bounds_Check()
        {
            var root = AppRoot.EnsureInitialized(new AppConfig());
            yield return LoadSceneAsync(root, SceneId.Settlement);

            var presenter = UnityEngine.Object.FindFirstObjectByType<SettlementPresenter>();
            Assert.IsNotNull(presenter, "SettlementPresenter must exist in Settlement scene.");

            var canvas = presenter!.GetComponentInParent<Canvas>();
            Assert.IsNotNull(canvas, "Canvas must exist.");

            // Supply realistic populated settlement snapshot
            var snap = new PublicSnapshot
            {
                SessionId = "settlement_multi",
                RoundId = "round_1",
                StateVersion = 2,
                EventSeq = 102,
                Cursor = new Mahjong.Contracts.Wire.StreamCursor { StreamVersion = 1, ProjectionSeq = 2 },
                View = new PublicMatchView
                {
                    Board = new PublicBoardView
                    {
                        WallRemaining = 40,
                        Phase = GamePhase.RoundEnd,
                        RoundWind = 0,
                        RoundNumber = 1,
                        Honba = 0,
                        RiichiSticks = 0,
                        DealerSeat = 0,
                        CurrentSeat = 0
                    },
                    Session = new PublicSessionSummary { Finished = true, FinishReason = "match_completed" },
                    SettlementRoundId = "round_1"
                }
            };
            for (int i = 0; i < 4; i++)
            {
                snap.View.Board.Players.Add(new PlayerPublicView { Seat = i, HandCount = 13 });
                snap.View.Board.Scores.Add(new ScoreView { Seat = i, Score = 25000 });
            }
            snap.View.Session.Rankings.AddRange(new int[] { 0, 1, 2, 3 });
            snap.View.Session.FinalScores.Add(new ScoreView { Seat = 0, Score = 35000 });
            snap.View.Session.FinalScores.Add(new ScoreView { Seat = 1, Score = 25000 });
            snap.View.Session.FinalScores.Add(new ScoreView { Seat = 2, Score = 22000 });
            snap.View.Session.FinalScores.Add(new ScoreView { Seat = 3, Score = 18000 });

            var settled = new ScoreSettled();
            settled.Payments.Add(new PaymentView { FromSeat = 1, ToSeat = 0, Amount = 3900 });

            snap.View.SettlementEvents.Add(new PublicEventEnvelope
            {
                EventType = Mahjong.Contracts.Wire.EventType.RonWin,
                EventSchemaVersion = ProtocolConstants.EventSchemaVersion,
                Visibility = EventVisibility.SettlementPublic,
                RonWin = new RonWin { Winner = 0, Loser = 1, Score = 3900, Han = 2, Fu = 30 }
            });
            snap.View.SettlementEvents.Add(new PublicEventEnvelope
            {
                EventType = Mahjong.Contracts.Wire.EventType.ScoreSettled,
                EventSchemaVersion = ProtocolConstants.EventSchemaVersion,
                Visibility = EventVisibility.SettlementPublic,
                ScoreSettled = settled
            });

            var playerBinding = PlayModeScriptedTableChannel.CreateBinding("settlement_multi", "room_multi", ProtocolRole.Player, 0);
            var playerSnap = PlayModeScriptedTableChannel.CreatePlayerSync("settlement_multi", "room_multi", 0, 1, 500).SyncResponse.Player;

            var state = new SessionViewState(1, TableConnectionState.Ready, playerBinding, playerSnap, snap, null, null, null);
            presenter.UpdateSessionState(state);

            // Aspect 1: 16:9 Standard (1280x720)
            Rect screen16x9 = new Rect(0, 0, 1280, 720);
            TestScreenshotHelper.ApplyViewport(canvas, 1280f, 720f, screen16x9);

            var backBtnRt = presenter.BackButton!.GetComponent<RectTransform>();
            var titleRt = presenter.TitleText!.GetComponent<RectTransform>();

            // Numeric assertion 1: Title and BackButton area and touch targets
            Vector3[] backCorners = new Vector3[4];
            backBtnRt.GetWorldCorners(backCorners);
            Assert.GreaterOrEqual(backCorners[2].x - backCorners[0].x, 80f, "16:9: Back button width >= 80");
            Assert.GreaterOrEqual(backCorners[2].y - backCorners[0].y, 36f, "16:9: Back button height >= 36");

            Vector3[] titleCorners = new Vector3[4];
            titleRt.GetWorldCorners(titleCorners);
            Assert.GreaterOrEqual(titleCorners[2].y, 300f, "16:9: Title text must be in top area");

            // Numeric assertion 2: All populated settlement texts (round, win, breakdown, payments, rankings, ledger) fit both viewports
            TestScreenshotHelper.AssertAllActiveTextCornersAndHeightsFitViewports(canvas);

            // Capture actual 21:9 ultrawide screenshot for verification
            TestScreenshotHelper.CaptureFrame("07_settlement_21x9_ultrawide.png", 2560, 1080);
            yield return null;
        }

        [UnityTest]
        public IEnumerator SettlementScene_PauseResume_Lifecycle_And_ButtonGating()
        {
            var root = AppRoot.EnsureInitialized(new AppConfig());
            yield return LoadSceneAsync(root, SceneId.Settlement);

            var presenter = UnityEngine.Object.FindFirstObjectByType<SettlementPresenter>();
            Assert.IsNotNull(presenter, "SettlementPresenter must exist.");
            Assert.IsNotNull(presenter!.BackButton, "BackButton must exist.");

            UiInputLifecycle.ResetForTest();

            // 1. Pause application / input lifecycle
            UiInputLifecycle.Instance.OnPause();
            Assert.IsFalse(UiInputLifecycle.Instance.AcceptingInput, "AcceptingInput must be false when paused");

            // Attempt submit during pause -> must be blocked
            ExecuteEvents.Execute(presenter.BackButton!.gameObject, new BaseEventData(EventSystem.current), ExecuteEvents.submitHandler);
            yield return null;
            Assert.AreEqual(SceneId.Settlement, root.Router.CurrentScene, "BackButton submit during pause must NOT navigate away from Settlement scene");

            // 2. Resume application / input lifecycle
            UiInputLifecycle.Instance.OnResume();
            Assert.IsTrue(UiInputLifecycle.Instance.AcceptingInput, "AcceptingInput must be restored on resume");

            // Submitting after resume must now succeed
            ExecuteEvents.Execute(presenter.BackButton.gameObject, new BaseEventData(EventSystem.current), ExecuteEvents.submitHandler);
            yield return null;

            float timeout = 3f;
            while (root.Router.CurrentScene != SceneId.Menu && timeout > 0f)
            {
                timeout -= Time.deltaTime;
                yield return null;
            }
            Assert.AreEqual(SceneId.Menu, root.Router.CurrentScene, "BackButton submit after resume must navigate to Menu scene");
        }

        [UnityTest]
        public IEnumerator SettlementScene_BackButton_RespondsToRealPointerClickLifecycle()
        {
            var root = AppRoot.EnsureInitialized(new AppConfig());
            yield return LoadSceneAsync(root, SceneId.Settlement);

            var presenter = UnityEngine.Object.FindFirstObjectByType<SettlementPresenter>();
            Assert.IsNotNull(presenter, "SettlementPresenter must exist.");
            Assert.IsNotNull(presenter!.BackButton, "BackButton must exist.");
            Assert.IsNotNull(presenter.BackButton!.GetComponent<UiPointerLifecycleTrigger>(),
                "Settlement BackButton must attach UiPointerLifecycleTrigger so real pointer clicks are not dropped.");

            UiInputLifecycle.ResetForTest();
            var ped = new PointerEventData(EventSystem.current)
            {
                pointerId = -1,
                position = new Vector2(100f, 100f),
                button = PointerEventData.InputButton.Left,
                eligibleForClick = true
            };
            ExecuteEvents.Execute(presenter.BackButton.gameObject, ped, ExecuteEvents.pointerDownHandler);
            ExecuteEvents.Execute(presenter.BackButton.gameObject, ped, ExecuteEvents.pointerUpHandler);
            ExecuteEvents.Execute(presenter.BackButton.gameObject, ped, ExecuteEvents.pointerClickHandler);

            float timeout = 3f;
            while (root.Router.CurrentScene != SceneId.Menu && timeout > 0f)
            {
                timeout -= Time.deltaTime;
                yield return null;
            }
            Assert.AreEqual(SceneId.Menu, root.Router.CurrentScene, "Real pointer click on Settlement BackButton must navigate to Menu.");
        }
    }
}
