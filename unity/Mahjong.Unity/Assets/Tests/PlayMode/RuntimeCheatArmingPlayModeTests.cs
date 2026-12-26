#nullable enable
using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Threading.Tasks;
using Mahjong.Client;
using Mahjong.Contracts;
using Mahjong.Domain;
using Mahjong.Unity.App;
using Mahjong.Unity.Table;
using Mahjong.Unity.UI;
using NUnit.Framework;
using UnityEngine;
using UnityEngine.TestTools;
using UnityEngine.UI;

namespace Mahjong.Unity.Tests.PlayMode
{
    /// <summary>
    /// Component PlayMode integration tests verifying that G2 Local Lite Tonpuusen and Hanchan
    /// entries enter RuntimeArming mode with 4s+20s turn timing, support arming/switching/cancelling
    /// via real TablePresenter buttons, and trigger armed cheats on next confirmed draw with manual resolution.
    /// </summary>
    [TestFixture]
    public sealed class RuntimeCheatArmingPlayModeTests
    {
        private AppRoot? _activeApp;
        private string? _activeRoot;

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
            yield return CleanupActive();
        }

        [UnityTest]
        [Timeout(240000)]
        public IEnumerator TonpuusenAndHanchan_EnterRuntimeArmingWithFourSecondClock_AndPresenterArmSwitchCancelWorks()
        {
            foreach (MatchLength length in new[] { MatchLength.Tonpuusen, MatchLength.Hanchan })
            {
                string root = NewShortRoot(length.ToString());
                AppRoot app = BootLocalLiteApp(root);
                _activeApp = app;
                _activeRoot = root;
                TablePresenter? presenter = null;
                yield return StartLocalMatchAndWaitPresenter(app, length, p => presenter = p);
                Assert.IsNotNull(presenter, length + " TablePresenter must bind.");

                PlayerTableViewState? initial = presenter!.LatestView;
                Assert.IsNotNull(initial?.Own?.Cheat);
                Assert.IsNotNull(initial?.Own?.Decision);
                PlayerCheatState cheat = initial!.Own!.Cheat!;
                Assert.AreEqual(PlayerCheatLifecycleMode.RuntimeArming, cheat.LifecycleMode);
                Assert.AreEqual(PlayerArmedDrawCheatKind.None, cheat.ArmedCheatKind);
                int initial = length == MatchLength.Tonpuusen ? 50 : 100;
                Assert.AreEqual(initial, cheat.CheatPoints);
                Assert.IsNull(cheat.ImmediateSleeveBloom, "Dealer initial hand must not trigger armed cheat.");
                Assert.IsNull(cheat.BeamSwap, "Dealer initial hand must not trigger beam swap.");
                Assert.IsNotNull(initial.Own.Decision!.Countdown, "4s+20s turn countdown must be active.");
                var feeField = typeof(TablePresenter).GetField("_cheatFeeFlashUntil", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance)!;
                var feeText = (TMPro.TextMeshProUGUI)typeof(TablePresenter).GetField("_cheatPointsText", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance)!.GetValue(presenter);
                Color feeBase = feeText.color;
                int initialLedgerCount = cheat.Ledger.Count;
                void AssertFreeArm()
                {
                    Assert.AreEqual(initialLedgerCount, presenter.LatestView!.Own!.Cheat!.Ledger.Count);
                    Assert.LessOrEqual((float)feeField.GetValue(presenter), Time.realtimeSinceStartup, "Free arming must not flash as a debit.");
                    Assert.AreEqual(feeBase, feeText.color);
                }

                // Arm SleeveBloom via real button
                ClickButton(presenter, "SleeveBloomButton");
                yield return WaitView(presenter, v => v.Own?.Cheat?.ArmedCheatKind == PlayerArmedDrawCheatKind.SleeveBloom && presenter.InteractionState.Pending == null, 15f, "arm-sleeve");
                Assert.AreEqual(PlayerArmedDrawCheatKind.SleeveBloom, presenter.LatestView!.Own!.Cheat!.ArmedCheatKind);
                Assert.AreEqual(initial, presenter.LatestView.Own.Cheat.CheatPoints, "Arming must be free before draw.");
                AssertFreeArm();

                // Free switch to BeamSwap
                ClickButton(presenter, "BeamSwapButton");
                yield return WaitView(presenter, v => v.Own?.Cheat?.ArmedCheatKind == PlayerArmedDrawCheatKind.BeamSwap && presenter.InteractionState.Pending == null, 15f, "switch-beam");
                Assert.AreEqual(PlayerArmedDrawCheatKind.BeamSwap, presenter.LatestView!.Own!.Cheat!.ArmedCheatKind);
                Assert.AreEqual(initial, presenter.LatestView.Own.Cheat.CheatPoints, "Switching arming must be free.");
                AssertFreeArm();

                // Free cancel by clicking BeamSwap again
                ClickButton(presenter, "BeamSwapButton");
                yield return WaitView(presenter, v => v.Own?.Cheat?.ArmedCheatKind == PlayerArmedDrawCheatKind.None && presenter.InteractionState.Pending == null, 15f, "cancel-beam");
                Assert.AreEqual(PlayerArmedDrawCheatKind.None, presenter.LatestView!.Own!.Cheat!.ArmedCheatKind);
                Assert.AreEqual(initial, presenter.LatestView.Own.Cheat.CheatPoints, "Cancelling arming must be free.");
                AssertFreeArm();

                yield return CleanupActive();
            }
        }

        [UnityTest]
        [Timeout(180000)]
        public IEnumerator LocalLite_ArmSleeveBloomBeforeDiscard_TriggersOnNextConfirmedDrawAndManualChoiceResolves()
        {
            string root = NewShortRoot("draw");
            AppRoot app = BootLocalLiteApp(root);
            _activeApp = app;
            _activeRoot = root;
            TablePresenter? presenter = null;
            yield return StartLocalMatchAndWaitPresenter(app, MatchLength.Tonpuusen, p => presenter = p);
            Assert.IsNotNull(presenter);

            // Arm SleeveBloom while dealer turn decision is open (for next draw)
            ClickButton(presenter!, "SleeveBloomButton");
            yield return WaitView(presenter!, v => v.Own?.Cheat?.ArmedCheatKind == PlayerArmedDrawCheatKind.SleeveBloom && presenter.InteractionState.Pending == null, 15f, "t2-arm-sleeve");
            Assert.AreEqual(50, presenter!.LatestView!.Own!.Cheat!.CheatPoints);

            // Discard dealer tile: select DrawnTile (or HandTile_0) and submit Discard
            if (presenter.LatestView.Own.DrawnTileId.HasValue)
            {
                ClickButton(presenter, "DrawnTile");
                yield return null;
                ClickButton(presenter, "DrawnTile");
            }
            else
            {
                ClickButton(presenter, "HandTile_0");
                yield return null;
                ClickButton(presenter, "HandTile_0");
            }
            yield return WaitView(presenter, v =>
                v.Board.Phase == PlayerGamePhase.RoundEnd ||
                v.Board.CurrentSeat != 0 ||
                (v.Own?.Decision != null && (HasAction(v.Own.Decision, PlayerActionKind.DrawTile) || HasAction(v.Own.Decision, PlayerActionKind.Pass))),
                15f, "t2-after-discard");

            // Drive until Seat 0 confirms DrawTile and receives SleeveBloom offer
            string lastActedDecisionId = string.Empty;
            float deadline = Time.realtimeSinceStartup + 45f;
            while (Time.realtimeSinceStartup < deadline)
            {
                PlayerTableViewState? v = presenter.LatestView;
                if (v?.Own?.Cheat?.ImmediateSleeveBloom != null)
                {
                    break;
                }

                if (v?.Board.Phase == PlayerGamePhase.RoundEnd)
                {
                    break;
                }

                PlayerDecisionState? dec = v?.Own?.Decision;
                if (dec != null &&
                    presenter.InteractionState.Pending == null &&
                    !string.Equals(lastActedDecisionId, dec.DecisionId, StringComparison.Ordinal))
                {
                    if (HasAction(dec, PlayerActionKind.DrawTile))
                    {
                        lastActedDecisionId = dec.DecisionId;
                        ClickButton(presenter, "DiscardButton");
                    }
                    else if (HasAction(dec, PlayerActionKind.Pass))
                    {
                        lastActedDecisionId = dec.DecisionId;
                        ClickButton(presenter, "PassButton");
                    }
                }

                yield return null;
            }

            PlayerTableViewState afterDraw = presenter.LatestView!;
            if (afterDraw.Board.Phase != PlayerGamePhase.RoundEnd)
            {
                Assert.IsNotNull(afterDraw.Own?.Cheat?.ImmediateSleeveBloom, "Armed SleeveBloom must trigger on confirmed draw.");
                Assert.AreEqual(40, afterDraw.Own!.Cheat!.CheatPoints, "Triggering must atomically deduct 10 points.");
                Assert.AreEqual(PlayerArmedDrawCheatKind.None, afterDraw.Own.Cheat.ArmedCheatKind);

                // Open SleeveBloom dialog and manually choose First (keep)
                ClickButton(presenter, "SleeveBloomButton");
                yield return null;
                ClickButton(presenter, "SleeveStoreButton");
                yield return WaitView(presenter, v => v.Own?.Cheat?.ImmediateSleeveBloom == null && presenter.InteractionState.Pending == null, 15f, "t2-resolve-sleeve");
                Assert.IsNull(presenter.LatestView!.Own!.Cheat!.ImmediateSleeveBloom);
                Assert.AreEqual(40, presenter.LatestView.Own.Cheat.CheatPoints, "Resolving offer must not charge again.");
            }
        }

        private static string NewShortRoot(string tag)
        {
            string dir = Path.GetFullPath(Path.Combine("build", "rt-pm-" + tag + "-" + Guid.NewGuid().ToString("N").Substring(0, 8)));
            Directory.CreateDirectory(dir);
            return dir;
        }

        private static AppRoot BootLocalLiteApp(string root)
        {
            LocalLiteRunContext.ResetForTest();
            LocalLiteRunContext.Initialize(Path.Combine(root, "lite-run"), "test", "test", "runtime-cheat-playmode");
            AppRoot? previous = UnityEngine.Object.FindFirstObjectByType<AppRoot>();
            if (previous != null)
            {
                UnityEngine.Object.DestroyImmediate(previous.gameObject);
            }

            var config = new AppConfig
            {
                localLiteMode = true,
                localLiteDataRoot = root,
                pumpBarrierTimeoutMs = 5000,
                closeTimeoutMs = 5000,
                cancelObservationMs = 50
            };
            return AppRoot.EnsureInitialized(config, null, root);
        }

        private static IEnumerator StartLocalMatchAndWaitPresenter(
            AppRoot app,
            MatchLength length,
            Action<TablePresenter> onFound)
        {
            Task<bool> menu = app.Router.LoadAsync(SceneId.Menu);
            yield return WaitTask(menu, 30f);
            Assert.IsTrue(menu.Result, "Menu must load.");
            yield return null;

            if (length == MatchLength.Tonpuusen)
            {
                ClickSceneButton("LocalLiteMatchLengthButton");
                yield return null;
            }

            ClickSceneButton("PlayButton");
            yield return null;
            ClickSceneButton("OpeningChoiceConfirm");

            float sceneDeadline = Time.realtimeSinceStartup + 30f;
            while (Time.realtimeSinceStartup < sceneDeadline && app.Router.CurrentScene != SceneId.Table)
            {
                yield return null;
            }
            Assert.AreEqual(SceneId.Table, app.Router.CurrentScene, "Expected Table scene after starting " + length);

            TablePresenter? presenter = null;
            float deadline = Time.realtimeSinceStartup + 30f;
            while (Time.realtimeSinceStartup < deadline)
            {
                presenter = UnityEngine.Object.FindFirstObjectByType<TablePresenter>();
                if (presenter != null &&
                    presenter.LatestView?.Own?.Cheat != null &&
                    presenter.LatestView.Own.Decision != null)
                {
                    onFound(presenter);
                    yield break;
                }

                yield return null;
            }

            Assert.Fail("Timed out waiting for TablePresenter and initial view in RuntimeArming mode.");
        }

        private static void ClickSceneButton(string name)
        {
            Button? button = GameObject.Find(name)?.GetComponent<Button>();
            Assert.IsNotNull(button, "Scene button not found: " + name);
            UiInputLifecycle.Instance.NotifySubmit(button!.gameObject);
            button.onClick.Invoke();
        }

        private static bool HasAction(PlayerDecisionState? decision, PlayerActionKind kind)
        {
            if (decision == null) return false;
            for (int i = 0; i < decision.Candidates.Count; i++)
            {
                if (decision.Candidates[i].Action == kind) return true;
            }
            return false;
        }

        private static void ClickButton(TablePresenter presenter, string name)
        {
            Button[] buttons = presenter.GetComponentsInChildren<Button>(true);
            for (int i = 0; i < buttons.Length; i++)
            {
                if (string.Equals(buttons[i].name, name, StringComparison.Ordinal))
                {
                    UiInputLifecycle.Instance.NotifySubmit(buttons[i].gameObject);
                    buttons[i].onClick.Invoke();
                    return;
                }
            }

            Assert.Fail("Button not found on TablePresenter: " + name);
        }

        private static IEnumerator WaitView(TablePresenter presenter, Func<PlayerTableViewState, bool> predicate, float timeoutSeconds, string label)
        {
            float deadline = Time.realtimeSinceStartup + timeoutSeconds;
            while (Time.realtimeSinceStartup < deadline)
            {
                if (presenter.LatestView != null && predicate(presenter.LatestView))
                {
                    yield break;
                }
                yield return null;
            }

            PlayerTableViewState? lv = presenter.LatestView;
            string diag = lv == null
                ? "view=null"
                : $"phase={lv.Board.Phase} seat={lv.Board.CurrentSeat} ver={lv.Identity.StateVersion} drawn={lv.Own?.DrawnTileId} dec={lv.Own?.Decision?.DecisionId ?? "null"} armed={lv.Own?.Cheat?.ArmedCheatKind} sleeve={lv.Own?.Cheat?.ImmediateSleeveBloom?.OfferId ?? "null"} pending={presenter.InteractionState.Pending?.Intent.Kind.ToString() ?? "null"} sel={presenter.InteractionState.Selection.Kind}";
            Assert.Fail($"Timed out waiting for TablePresenter view [{label}]: {diag}");
        }

        private static IEnumerator WaitTask(Task task, float timeoutSeconds)
        {
            float deadline = Time.realtimeSinceStartup + timeoutSeconds;
            while (!task.IsCompleted && Time.realtimeSinceStartup < deadline)
            {
                yield return null;
            }
            Assert.IsTrue(task.IsCompleted, "Timed out waiting for async task.");
        }

        private IEnumerator CleanupActive()
        {
            AppRoot? app = _activeApp;
            string? root = _activeRoot;
            _activeApp = null;
            _activeRoot = null;

            LocalTableChannelFactory.DisableMatchModeForTest();
            if (app != null && app.Composition != null)
            {
                Task<ShutdownResult> shutdown = app.Composition.ShutdownAsync("RUNTIME_CHEAT_PM_TEARDOWN");
                float deadline = Time.realtimeSinceStartup + 15f;
                while (!shutdown.IsCompleted && Time.realtimeSinceStartup < deadline)
                {
                    yield return null;
                }
            }

            if (app != null)
            {
                UnityEngine.Object.DestroyImmediate(app.gameObject);
            }

            LocalLiteRunContext.ResetForTest();
            UiInputLifecycle.ResetForTest();
            try
            {
                if (!string.IsNullOrEmpty(root) && Directory.Exists(root))
                {
                    Directory.Delete(root, recursive: true);
                }
            }
            catch
            {
                // Ignore temp cleanup failure on Windows handle release timing.
            }

            yield return null;
        }
    }
}
