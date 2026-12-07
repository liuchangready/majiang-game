#nullable enable
using System;
using System.Collections;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Mahjong.Client;
using Mahjong.Contracts;
using Mahjong.Unity.AiPreflight;
using Mahjong.Unity.Table;
using Mahjong.Unity.UI;
using Mahjong.Unity.UI.Session;
using UnityEngine;
using UnityEngine.EventSystems;
using UnityEngine.UI;

namespace Mahjong.Unity.App
{
    public sealed class GameBootstrapper : MonoBehaviour
    {
        [SerializeField] private AppConfig _config = new AppConfig();
        [SerializeField] private UiTheme? _theme;

        // Automated Player smoke runs are synthetic: the OS window may never be
        // foreground on a build agent, so the focus-loss input gate would reject
        // the programmatic click before the real Button listener sees it. This
        // flag only neutralises that environment gate; the pointer gesture,
        // Button.onClick and the production route remain exactly the real ones.
        private bool _smokeInputOverride;
        private bool _startupBlocked;

        private void Awake()
        {
            DontDestroyOnLoad(gameObject);

            string[] args = Environment.GetCommandLineArgs();
            string? smokeDataPath = null;
            for (int i = 0; i + 1 < args.Length; i++)
                if (args[i] == "-smoke-data") { smokeDataPath = args[i + 1]; break; }

#if G2_LOCAL_LITE
            _config.localLiteMode = true;
            try
            {
                string liteRunId = DateTime.UtcNow.ToString("yyyyMMddTHHmmssfffZ") + "-" + Guid.NewGuid().ToString("N");
                string liteBase = string.IsNullOrWhiteSpace(smokeDataPath) ? Application.persistentDataPath : Path.GetFullPath(smokeDataPath);
                string liteRoot = Path.Combine(liteBase, "G2LocalLite", "runs", liteRunId);
                Directory.CreateDirectory(Path.Combine(liteRoot, "logs"));
                string buildIdentityPath = Path.Combine(Application.streamingAssetsPath, "G2LocalLiteBuild.json");
                string buildIdentity = File.Exists(buildIdentityPath) ? File.ReadAllText(buildIdentityPath) : "{\"identity\":\"unknown\"}";
                LocalLiteRunContext.Initialize(liteRoot, Application.version, Application.buildGUID, buildIdentity);
                if (!string.IsNullOrEmpty(LocalLiteRunContext.LastFailure)) throw new IOException(LocalLiteRunContext.LastFailure);
                _config.localLiteDataRoot = liteRoot;
            }
            catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException || ex is ArgumentException || ex is System.Security.SecurityException)
            {
                _startupBlocked = true;
                Debug.LogError("LOCAL_LITE_STARTUP_STORAGE_UNAVAILABLE");
                return;
            }
#endif

            // The local Player smoke runs against an isolated absolute persistent
            // root so it never reads or writes the real user's save/outbox. The
            // default launch keeps Application.persistentDataPath.
            string? persistentDataPath = null;
            for (int i = 0; i < args.Length; i++)
            {
                if (args[i] == "-smoke-data" && i + 1 < args.Length)
                {
                    persistentDataPath = _config.localLiteMode ? _config.localLiteDataRoot : args[i + 1];
                    break;
                }
            }

            // Automated smoke runs may start without OS focus on a build agent.
            // Keep the player loop alive and make each synthetic click immune to
            // a focus-loss gate the harness cannot control, so the smoke tests the
            // real menu route instead of the window manager.
            for (int i = 0; i < args.Length; i++)
            {
                    if (args[i] == "-smoke-test" || args[i] == "-smoke-localhost" || args[i] == "-g2-local-lite-lifecycle" || args[i] == "-local-lite-l1-verify")
                {
                    Application.runInBackground = true;
                    _smokeInputOverride = true;
                    Debug.Log("SMOKE_INPUT_OVERRIDE: focus/pause gates cleared per synthetic smoke click; pointer and Button.onClick remain real.");
                    break;
                }
            }

            ApplyLocalLiteCommandLineOverrides(args, _config);

            AppRoot.EnsureInitialized(_config, _theme,
                string.IsNullOrWhiteSpace(persistentDataPath) ? _config.localLiteDataRoot : persistentDataPath);
        }

        private async void Start()
        {
            if (_startupBlocked) return;
            Debug.Log("BOOTSTRAPPER_START: Initializing Menu load...");
#if G2_LOCAL_LITE
            LocalLiteRunContext.RecordStage(null, "boot");
#endif
            if (AppRoot.Instance != null && AppRoot.Instance.Router != null)
            {
                bool success = await AppRoot.Instance.Router.LoadAsync(SceneId.Menu);
                if (!success)
                {
                    Debug.LogError("BOOT_SCENE_LOAD_FAILED: Failed to load Menu scene from Boot.");
                    return;
                }
                Debug.Log("BOOT_SCENE_LOAD_SUCCESS: Menu scene loaded.");

                string[] args = Environment.GetCommandLineArgs();
                for (int i = 0; i < args.Length; i++)
                {
                    if (args[i] == "-smoke-test" && i + 1 < args.Length)
                    {
                        string dir = args[i + 1];
                        StartCoroutine(RunSmokeSequence(dir));
                        break;
                    }

                    if (args[i] == "-smoke-localhost" && i + 1 < args.Length)
                    {
                        string dir = args[i + 1];
                        StartCoroutine(RunLocalHostSmokeSequence(dir));
                        break;
                    }

                    if (args[i] == "-g2-local-lite-lifecycle")
                    {
                        StartCoroutine(RunLocalLiteLifecycleSequence());
                        break;
                    }

                    if (args[i] == "-local-lite-l1-verify" && i + 1 < args.Length)
                    {
                        string dir = args[i + 1];
                        int rounds = ParseIntArg(args, "-local-lite-l1-rounds", 1);
                        StartCoroutine(RunLocalLiteL1VerifySequence(dir, rounds));
                        break;
                    }
                }
            }
        }

        private void CaptureFrame(string path)
        {
            int w = Screen.width;
            int h = Screen.height;
            var tex = new Texture2D(w, h, TextureFormat.RGB24, false);
            tex.ReadPixels(new Rect(0, 0, w, h), 0, 0);
            tex.Apply();
            byte[] bytes = ImageConversion.EncodeToPNG(tex);
            File.WriteAllBytes(path, bytes);
            Destroy(tex);
        }

        private void DispatchPointerClick(GameObject target)
        {
            if (_smokeInputOverride)
            {
                // Same-frame clear: no queued focus event can re-arm the gate
                // between this and UiPointerLifecycleTrigger.TryArm.
                UiInputLifecycle.Instance.OnResume();
                UiInputLifecycle.Instance.OnFocusGained();
            }

            var data = new PointerEventData(EventSystem.current)
            {
                pointerId = -1,
                button = PointerEventData.InputButton.Left,
                eligibleForClick = true
            };
            ExecuteEvents.Execute(target, data, ExecuteEvents.pointerDownHandler);
            ExecuteEvents.Execute(target, data, ExecuteEvents.pointerUpHandler);
            ExecuteEvents.Execute(target, data, ExecuteEvents.pointerClickHandler);
        }

        private IEnumerator RunSmokeSequence(string screenshotDir)
        {
            Directory.CreateDirectory(screenshotDir);
            Debug.Log($"SMOKE_START: Output directory={screenshotDir}");

            // 1. Wait for Menu scene to settle
            for (int f = 0; f < 10; f++) yield return null;
            yield return new WaitForEndOfFrame();

            string shot1 = Path.Combine(screenshotDir, "01-menu.png");
            CaptureFrame(shot1);
            yield return new WaitForSeconds(0.2f);
            Debug.Log($"SMOKE_CAPTURED: 01-menu.png (exists={File.Exists(shot1)})");

            // 2. Navigate to Lobby
            Debug.Log("SMOKE_STEP:NAVIGATE_TO_LOBBY");
            var playBtn = GameObject.Find("PlayButton");
            if (playBtn != null)
            {
                DispatchPointerClick(playBtn);
            }
            else
            {
                Debug.LogError("SMOKE_ERROR: PlayButton not found!");
                Application.Quit(1);
                yield break;
            }

            // Wait for Lobby scene to load
            float timer = 0f;
            while (AppRoot.Instance?.Router?.CurrentScene != SceneId.Lobby && timer < 10f)
            {
                timer += Time.unscaledDeltaTime;
                yield return null;
            }

            if (AppRoot.Instance?.Router?.CurrentScene != SceneId.Lobby)
            {
                Debug.LogError("SMOKE_ERROR: Failed to transition to Lobby within 10s!");
                Application.Quit(2);
                yield break;
            }

            for (int f = 0; f < 10; f++) yield return null;
            yield return new WaitForEndOfFrame();

            Debug.Log("SMOKE_STEP:LOBBY_LOADED");
            string shot2 = Path.Combine(screenshotDir, "02-lobby.png");
            CaptureFrame(shot2);
            yield return new WaitForSeconds(0.2f);
            Debug.Log($"SMOKE_CAPTURED: 02-lobby.png (exists={File.Exists(shot2)})");

            // 3. Navigate back to Menu
            Debug.Log("SMOKE_STEP:NAVIGATE_TO_MENU");
            var backBtn = GameObject.Find("BackButton");
            if (backBtn != null)
            {
                DispatchPointerClick(backBtn);
            }
            else
            {
                Debug.LogError("SMOKE_ERROR: BackButton not found!");
                Application.Quit(3);
                yield break;
            }

            // Wait for Menu scene to return
            timer = 0f;
            while (AppRoot.Instance?.Router?.CurrentScene != SceneId.Menu && timer < 10f)
            {
                timer += Time.unscaledDeltaTime;
                yield return null;
            }

            if (AppRoot.Instance?.Router?.CurrentScene != SceneId.Menu)
            {
                Debug.LogError("SMOKE_ERROR: Failed to return to Menu within 10s!");
                Application.Quit(4);
                yield break;
            }

            for (int f = 0; f < 10; f++) yield return null;
            yield return new WaitForEndOfFrame();

            Debug.Log("SMOKE_STEP:MENU_RETURNED");
            string shot3 = Path.Combine(screenshotDir, "03-menu-returned.png");
            CaptureFrame(shot3);
            yield return new WaitForSeconds(0.2f);
            Debug.Log($"SMOKE_CAPTURED: 03-menu-returned.png (exists={File.Exists(shot3)})");

            // 4. Open Quit modal
            var quitBtn = GameObject.Find("QuitButton");
            if (quitBtn != null)
            {
                DispatchPointerClick(quitBtn);
            }
            else
            {
                Debug.LogError("SMOKE_ERROR: QuitButton not found!");
                Application.Quit(5);
                yield break;
            }

            for (int f = 0; f < 5; f++) yield return null;
            var modal = FindFirstObjectByType<ModalPresenter>();
            if (modal == null || !modal.IsOpen)
            {
                Debug.LogError("SMOKE_ERROR: ModalPresenter failed to open!");
                Application.Quit(6);
                yield break;
            }
            Debug.Log("SMOKE_STEP:MODAL_OPEN");

            // 5. Cancel Quit modal
            var cancelBtn = GameObject.Find("CancelButton");
            if (cancelBtn != null)
            {
                DispatchPointerClick(cancelBtn);
            }
            else
            {
                Debug.LogError("SMOKE_ERROR: CancelButton not found in modal!");
                Application.Quit(7);
                yield break;
            }

            for (int f = 0; f < 5; f++) yield return null;
            if (modal.IsOpen)
            {
                Debug.LogError("SMOKE_ERROR: Modal remained open after CancelButton click!");
                Application.Quit(8);
                yield break;
            }
            Debug.Log("SMOKE_STEP:MODAL_CANCEL_CLICKED");

            // 6. Reopen Quit modal
            quitBtn = GameObject.Find("QuitButton");
            if (quitBtn != null)
            {
                DispatchPointerClick(quitBtn);
            }
            for (int f = 0; f < 5; f++) yield return null;
            if (!modal.IsOpen)
            {
                Debug.LogError("SMOKE_ERROR: Modal failed to reopen!");
                Application.Quit(9);
                yield break;
            }
            Debug.Log("SMOKE_STEP:MODAL_REOPENED");

            yield return new WaitForEndOfFrame();
            string shot4 = Path.Combine(screenshotDir, "04-quit-modal.png");
            CaptureFrame(shot4);
            yield return new WaitForSeconds(0.2f);
            Debug.Log($"SMOKE_CAPTURED: 04-quit-modal.png (exists={File.Exists(shot4)})");

            // 7. Confirm Quit
            var confirmBtn = GameObject.Find("ConfirmButton");
            if (confirmBtn == null)
            {
                Debug.LogError("SMOKE_ERROR: ConfirmButton not found in modal!");
                Application.Quit(10);
                yield break;
            }

            Debug.Log("SMOKE_STEP:MODAL_CONFIRM_CLICKED");
            DispatchPointerClick(confirmBtn);

            // Wait for shutdown and application quit to be triggered by RequestQuit()
            float quitTimer = 0f;
            while (quitTimer < 5.0f)
            {
                quitTimer += Time.unscaledDeltaTime;
                yield return null;
            }

            // If we are still running after 5 seconds, the quit flow did not complete
            Debug.LogError("SMOKE_ERROR: Application did not quit after modal confirmation!");
            Application.Quit(12);
        }

        /// <summary>
        /// Real menu -&gt; Lobby -&gt; StartLocalGame -&gt; Table smoke. It exercises the
        /// production AppComposition default factory (the accepted pure .NET local
        /// host), waits for a real snapshot, submits one legal player action and
        /// requires an incremental confirmed visible event before returning to the
        /// menu. It never references LocalHost types or reads a save directory.
        /// </summary>
        private IEnumerator RunLocalHostSmokeSequence(string screenshotDir)
        {
            Directory.CreateDirectory(screenshotDir);
            Debug.Log($"LOCAL_SMOKE_START: Output directory={screenshotDir}");

            for (int f = 0; f < 10; f++) yield return null;
            yield return new WaitForEndOfFrame();

            string shot1 = Path.Combine(screenshotDir, "01-menu.png");
            CaptureFrame(shot1);
            Debug.Log($"SMOKE_CAPTURED: 01-menu.png (exists={File.Exists(shot1)})");

            var playBtn = GameObject.Find("PlayButton");
            if (playBtn == null)
            {
                FailLocalSmoke("PlayButton not found", 21);
                yield break;
            }

            Debug.Log("SMOKE_STEP:NAVIGATE_TO_LOBBY");
            DispatchPointerClick(playBtn);

            yield return WaitForScene(SceneId.Lobby, 15f);
            if (AppRoot.Instance?.Router?.CurrentScene != SceneId.Lobby)
            {
                FailLocalSmoke("Lobby did not load", 22);
                yield break;
            }

            for (int f = 0; f < 10; f++) yield return null;
            yield return new WaitForEndOfFrame();
            Debug.Log("SMOKE_STEP:LOBBY_LOADED");
            string shot2 = Path.Combine(screenshotDir, "02-lobby.png");
            CaptureFrame(shot2);

            var startGo = GameObject.Find("StartLocalGameButton");
            var startButton = startGo != null ? startGo.GetComponent<Button>() : null;
            if (startButton == null)
            {
                FailLocalSmoke("StartLocalGameButton not found", 23);
                yield break;
            }

            if (!startButton.interactable)
            {
                FailLocalSmoke("StartLocalGameButton is disabled: production capability is not available", 24);
                yield break;
            }

            // DispatchPointerClick clears the environment focus/pause gate on the
            // smoke path in the same frame as the real pointer gesture and
            // Button.onClick; the production focus pause behaviour is unchanged.
            Debug.Log("SMOKE_STEP:LOCAL_START_CLICKED");
            DispatchPointerClick(startButton.gameObject);

            yield return WaitForScene(SceneId.Table, 30f);
            if (AppRoot.Instance?.Router?.CurrentScene != SceneId.Table)
            {
                FailLocalSmoke(
                    "Table did not load after StartLocalGame (startInFlight=" +
                    (AppRoot.Instance?.Router?.IsStartInFlight ?? false) +
                    ", startButtonInteractable=" + startButton.interactable + ")",
                    25);
                yield break;
            }

            Debug.Log("SMOKE_STEP:LOCAL_TABLE_LOADED");

            var composition = AppRoot.Instance?.Composition;
            if (composition == null)
            {
                FailLocalSmoke("AppComposition missing", 26);
                yield break;
            }

            float readyTimer = 0f;
            SessionCoordinator? coordinator = composition.SessionCoordinator;
            while (readyTimer < 30f &&
                   (coordinator == null ||
                    coordinator.Current.State != TableConnectionState.Ready ||
                    coordinator.Current.Binding == null ||
                    coordinator.Current.PlayerSnapshot == null))
            {
                readyTimer += Time.unscaledDeltaTime;
                yield return null;
                coordinator = composition.SessionCoordinator;
            }

            if (coordinator == null ||
                coordinator.Current.State != TableConnectionState.Ready ||
                coordinator.Current.Binding == null ||
                coordinator.Current.PlayerSnapshot == null)
            {
                FailLocalSmoke("Real local session did not reach Ready with a snapshot", 27);
                yield break;
            }

            SessionViewState baseline = coordinator.Current;
            Debug.Log(
                "SMOKE_STEP:LOCAL_SNAPSHOT" +
                " room=" + baseline.Binding!.RoomId +
                " seat=" + baseline.Binding.SeatId +
                " session=" + baseline.Binding.SessionId +
                " stateVersion=" + baseline.PlayerSnapshot!.StateVersion +
                " hand=" + baseline.PlayerSnapshot.PrivateView?.ClosedTiles.Count);

            string shot3 = Path.Combine(screenshotDir, "03-local-table.png");
            CaptureFrame(shot3);
            Debug.Log($"SMOKE_CAPTURED: 03-local-table.png (exists={File.Exists(shot3)})");

            var mapper = new PlayerTableProjectionMapper(new SystemTableClientClock());
            PlayerTableViewState view = mapper.Project(coordinator.Current);
            float decisionTimer = 0f;
            while (decisionTimer < 15f && (view.Own?.Decision == null || view.Own.Decision.Candidates.Count == 0))
            {
                decisionTimer += Time.unscaledDeltaTime;
                yield return null;
                coordinator = composition.SessionCoordinator;
                if (coordinator == null) break;
                view = mapper.Project(coordinator.Current);
            }

            if (coordinator == null || view.Own?.Decision == null || view.Own.Decision.Candidates.Count == 0)
            {
                FailLocalSmoke("No legal player decision was confirmed", 28);
                yield break;
            }

            var intentFactory = new TableCommandIntentFactory(new SystemTableClientClock());
            var observer = new ConfirmedVisibleEventObserver(coordinator);
            coordinator.ReceiptResolved += observer.OnReceiptResolved;
            ConfirmedVisibleActionEvent? confirmedEvent = null;
            TableCommandIntent? lastIntent = null;
            string lastAction = "none";
            try
            {
                // A response-window decision may legitimately contain no
                // DiscardTile candidate. Its real action can be committed with
                // an empty incremental batch (for example a domain event that
                // has no protocol projection yet); never invent an animation
                // for it. Advance through real Client actions until a confirmed
                // visible event arrives, or fail with the observed batch chain.
                const int maxActions = 3;
                for (int attempt = 0; attempt < maxActions && confirmedEvent == null; attempt++)
                {
                    view = mapper.Project(coordinator.Current);
                    float nextDecisionTimer = 0f;
                    while (nextDecisionTimer < 15f && (view.Own?.Decision == null || view.Own.Decision.Candidates.Count == 0))
                    {
                        nextDecisionTimer += Time.unscaledDeltaTime;
                        yield return null;
                        coordinator = composition.SessionCoordinator;
                        if (coordinator == null) break;
                        view = mapper.Project(coordinator.Current);
                    }

                    if (coordinator == null || view.Own?.Decision == null || view.Own.Decision.Candidates.Count == 0)
                    {
                        Debug.LogError(
                            "SMOKE_OBSERVER: no further legal decision action=" + lastAction +
                            " " + observer.ReceiptSummary + " " + observer.DescribeBatches());
                        FailLocalSmoke("No legal player decision was confirmed", 28);
                        yield break;
                    }

                    PlayerLegalActionState? action = null;
                    for (int i = 0; i < view.Own.Decision.Candidates.Count; i++)
                    {
                        if (view.Own.Decision.Candidates[i].Action == PlayerActionKind.DiscardTile)
                        {
                            action = view.Own.Decision.Candidates[i];
                            break;
                        }
                    }

                    action ??= view.Own.Decision.Candidates[0];
                    lastAction = action.Action + "/" + action.RawActionType;
                    Debug.Log(
                        "SMOKE_STEP:LOCAL_ACTION_SELECTED" +
                        " action=" + action.Action +
                        " rawActionType=" + action.RawActionType +
                        " option=" + (string.IsNullOrEmpty(action.OptionId) ? "<none>" : action.OptionId) +
                        " tiles=" + action.TileIds.Count +
                        " attempt=" + (attempt + 1) +
                        " decisionCandidates=" + view.Own.Decision.Candidates.Count);

                    string requestId = "smoke-" + Guid.NewGuid().ToString("N");
                    var ownerContext = new TableCommandOwnerContext(
                        new RequestId(requestId),
                        new RequestScopeId(view.Identity.ScopeId),
                        new StateVersion(view.Identity.StateVersion),
                        new OwnerEpoch(view.Identity.OwnerEpoch));

                    TableCommandIntent intent;
                    try
                    {
                        intent = intentFactory.CreateSubmitAction(view, action, ownerContext);
                    }
                    catch (Exception exception)
                    {
                        FailLocalSmoke("Legal action intent failed: " + exception.GetType().Name, 29);
                        yield break;
                    }

                    lastIntent = intent;
                    ulong versionBefore = coordinator.Current.PlayerSnapshot?.StateVersion ?? 0UL;
                    observer.BeginAction(coordinator.Current, requestId, view.Identity.ScopeId, action.Action);
                    Task<CommandSubmission> submit = coordinator.SubmitAsync(intent.Command, CancellationToken.None);
                    float submitTimer = 0f;
                    while (submitTimer < 10f && !submit.IsCompleted)
                    {
                        submitTimer += Time.unscaledDeltaTime;
                        yield return null;
                    }

                    if (!submit.IsCompleted || submit.IsFaulted || submit.IsCanceled || !submit.Result.Sent)
                    {
                        FailLocalSmoke("Legal player action was not sent", 30);
                        yield break;
                    }

                    float eventTimer = 0f;
                    bool receiptLogged = false;
                    while (eventTimer < 20f)
                    {
                        confirmedEvent = observer.TryGetConfirmation();
                        if (confirmedEvent != null)
                        {
                            break;
                        }

                        if (observer.HasAppliedReceipt)
                        {
                            ulong? appliedCommand = observer.AppliedCommandVersion;
                            if (!receiptLogged)
                            {
                                receiptLogged = true;
                                Debug.Log(
                                    "SMOKE_STEP:LOCAL_ACTION_APPLIED_WAITING_EVENT" +
                                    " action=" + lastAction +
                                    " " + observer.ReceiptSummary +
                                    " stateVersionBefore=" + versionBefore);
                            }

                            if (appliedCommand.HasValue &&
                                observer.FindActionPublication(appliedCommand.Value) != null)
                            {
                                // The action's own publication has been accepted;
                                // if it carried no matching visible event, this is
                                // a confirmed state-only action, not a timeout.
                                break;
                            }
                        }

                        eventTimer += Time.unscaledDeltaTime;
                        yield return null;
                    }

                    confirmedEvent ??= observer.TryGetConfirmation();
                    if (confirmedEvent != null)
                    {
                        break;
                    }

                    if (observer.HasAppliedReceipt)
                    {
                        ulong? appliedCommand = observer.AppliedCommandVersion;
                        ObservedVisibleEventBatch? publication = appliedCommand.HasValue
                            ? observer.FindActionPublication(appliedCommand.Value)
                            : null;
                        Debug.LogWarning(
                            "SMOKE_STEP:LOCAL_ACTION_STATE_ONLY" +
                            " action=" + lastAction +
                            " publicationStateVersion=" + (publication == null ? "none" : publication.StateVersion.ToString()) +
                            " publicationEvents=" + (publication == null ? -1 : publication.Events.Count) +
                            " " + observer.ReceiptSummary +
                            " baseline=" + versionBefore +
                            " " + observer.DescribeBatches());
                        if (publication == null)
                        {
                            Debug.LogError(
                                "SMOKE_OBSERVER: the Applied action publication was never accepted" +
                                " action=" + lastAction +
                                " " + observer.ReceiptSummary +
                                " " + observer.DescribeBatches());
                            FailLocalSmoke("Applied action publication was not observed", 31);
                            yield break;
                        }

                        if (!SmokeActionEventPolicy.AllowsEmptyPublication(action.Action))
                        {
                            if (publication.Events.Count > 0)
                            {
                                Debug.LogError(
                                    "SMOKE_OBSERVER: the action publication carried events, but none matched the required type/acting seat" +
                                    " action=" + lastAction +
                                    " requirement=" + SmokeActionEventPolicy.DescribeRequirement(action.Action) +
                                    " publicationStateVersion=" + publication.StateVersion +
                                    " publicationEventSeq=" + publication.EventSeq +
                                    " " + observer.ReceiptSummary +
                                    " " + observer.DescribeBatches());
                                FailLocalSmoke("Action publication events did not match the action's required type/seat", 31);
                                yield break;
                            }

                            Debug.LogError(
                                "SMOKE_OBSERVER: action requires a visible event, but its Applied publication was empty" +
                                " action=" + lastAction +
                                " requirement=" + SmokeActionEventPolicy.DescribeRequirement(action.Action) +
                                " publicationStateVersion=" + publication.StateVersion +
                                " publicationEventSeq=" + publication.EventSeq +
                                " " + observer.ReceiptSummary +
                                " " + observer.DescribeBatches());
                            FailLocalSmoke("Action requires a visible event but its publication was empty", 31);
                            yield break;
                        }

                        // Only the explicit state-only action above may continue.
                        // A Pass publication may carry a window/settlement event
                        // for another seat; it is never this request's confirmation.
                        // The next real action must still confirm itself.
                        continue;
                    }

                    Debug.LogError(
                        "SMOKE_OBSERVER: " + observer.DescribeAction() +
                        " action=" + lastAction +
                        " currentStateVersion=" + (coordinator.Current.PlayerSnapshot?.StateVersion ?? 0UL) +
                        " currentBatch=" + coordinator.Current.VisibleEventBatch.Kind +
                        " currentBatchCount=" + coordinator.Current.VisibleEventBatch.Events.Count +
                        " " + observer.ReceiptSummary +
                        " " + observer.DescribeBatches());
                    FailLocalSmoke("No incremental confirmed visible event after the legal action", 31);
                    yield break;
                }

                if (confirmedEvent == null || lastIntent == null)
                {
                    Debug.LogError(
                        "SMOKE_OBSERVER: no confirmed action event after bounded actions" +
                        " action=" + lastAction +
                        " " + observer.ReceiptSummary +
                        " " + observer.DescribeBatches());
                    FailLocalSmoke("No incremental confirmed visible event after the legal action", 31);
                    yield break;
                }

                Debug.Log(
                    "SMOKE_STEP:LOCAL_ACTION_SUBMITTED" +
                    " kind=" + lastIntent.Kind +
                    " action=" + lastAction +
                    " stateVersion=" + confirmedEvent.Batch.StateVersion +
                    " commandVersion=" + confirmedEvent.CommandVersion);
                Debug.Log(
                    "SMOKE_STEP:LOCAL_VISIBLE_EVENT" +
                    " batch=" + confirmedEvent.Batch.Kind +
                    " count=" + confirmedEvent.Batch.Events.Count +
                    " type=" + confirmedEvent.Event.Type +
                    " seq=" + confirmedEvent.Event.EventSeq +
                    " commandVersion=" + confirmedEvent.Event.CommandVersion +
                    " stateVersion=" + confirmedEvent.Batch.StateVersion);
                Debug.Log("SMOKE_OBSERVER_ACCEPTED: " + observer.DescribeAction() + " " + observer.DescribeBatches());
            }
            finally
            {
                coordinator.ReceiptResolved -= observer.OnReceiptResolved;
                observer.Dispose();
            }

            string shot4 = Path.Combine(screenshotDir, "04-local-action.png");
            CaptureFrame(shot4);
            Debug.Log($"SMOKE_CAPTURED: 04-local-action.png (exists={File.Exists(shot4)})");

            Debug.Log("SMOKE_STEP:LOCAL_RETURN_TO_MENU");
            Task<bool> back = AppRoot.Instance!.Router.ReturnToMenuAsync();
            float backTimer = 0f;
            while (backTimer < 20f && !back.IsCompleted)
            {
                backTimer += Time.unscaledDeltaTime;
                yield return null;
            }

            if (!back.IsCompleted || !back.Result || AppRoot.Instance.Router.CurrentScene != SceneId.Menu)
            {
                FailLocalSmoke("ReturnToMenu after a real local table failed", 32);
                yield break;
            }

            Debug.Log("SMOKE_STEP:LOCAL_RETURNED_MENU");
            Debug.Log("SMOKE_SUCCESS: Local host player smoke completed.");

            AppRoot.Instance.Router.RequestQuit();

            float quitTimer = 0f;
            while (quitTimer < 8f)
            {
                quitTimer += Time.unscaledDeltaTime;
                yield return null;
            }

            FailLocalSmoke("Application did not quit after local smoke returned to menu", 33);
        }

        [Serializable]
        private sealed class LiteLifecycleEvidence
        {
            public string status = "NOT_RUN";
            public string failure = string.Empty;
            public string[] cases = Array.Empty<string>();
            public string[] rooms = Array.Empty<string>();
            public string[] rounds = Array.Empty<string>();
            public string[] scopes = Array.Empty<string>();
            public long[] generations = Array.Empty<long>();
        public string acceptedActionRequestId = string.Empty;
        public string acceptedActionEvent = string.Empty;
        public string settlementRoundId = string.Empty;
            public bool roomClosed;
        }

        private IEnumerator RunLocalLiteLifecycleSequence()
        {
            var evidence = new LiteLifecycleEvidence();
            var cases = new List<string>();
            var rooms = new List<string>();
            var rounds = new List<string>();
            var scopes = new List<string>();
            var generations = new List<long>();
            string[] sequence = { "random", "pon", "random", "chi", "riichi", "random", "closed-kan", "dealer-tsumo", "random", "pon" };
            AppRoot? app = AppRoot.Instance;
            LocalTableChannelFactory? factory = app?.Composition.ChannelFactory as LocalTableChannelFactory;
            string failure = app == null || factory == null || !app.Composition.Config.localLiteMode
                ? "LITE_PLAYER_CONTEXT_UNAVAILABLE"
                : string.Empty;
            for (int i = 0; i < sequence.Length && failure.Length == 0; i++)
            {
                string scenario = sequence[i];
                Task<LocalGameStartResult> start = app!.Router.StartLocalGameAsync(scenario == "random" ? null : scenario);
                float deadline = Time.realtimeSinceStartup + 60f;
                while (!start.IsCompleted && Time.realtimeSinceStartup < deadline) yield return null;
                if (!start.IsCompleted || start.IsFaulted || start.Result.Status != LocalGameStartStatus.Started)
                {
                    failure = "LITE_START_FAILED_" + scenario;
                    break;
                }
                SessionCoordinator? coordinator = app.Composition.SessionCoordinator;
                while ((coordinator == null || coordinator.Current.State != TableConnectionState.Ready ||
                        coordinator.Current.PlayerSnapshot == null || coordinator.Current.Binding == null) &&
                       Time.realtimeSinceStartup < deadline)
                {
                    yield return null;
                    coordinator = app.Composition.SessionCoordinator;
                }
                if (coordinator?.Current.PlayerSnapshot == null || coordinator.Current.Binding == null)
                {
                    failure = "LITE_SESSION_NOT_READY_" + scenario;
                    break;
                }
                string room = factory!.RoomId;
                string round = coordinator.Current.PlayerSnapshot.RoundId;
                string scope = coordinator.Current.Binding.ScopeId;
                if (string.IsNullOrWhiteSpace(round) || string.IsNullOrWhiteSpace(scope) || !factory.IsRoomOpen)
                {
                    failure = "LITE_SCOPE_OR_ROOM_MISSING_" + scenario;
                    break;
                }
                cases.Add(scenario);
                rooms.Add(room);
                rounds.Add(round);
                scopes.Add(scope);
                generations.Add(coordinator.Generation);

                // Bind one real client command to the fixed dealer-tsumo fixture
                // in this same-package lifecycle run. This is automated Client
                // input, not physical mouse evidence.
                if (scenario == "dealer-tsumo")
                {
                    var mapper = new PlayerTableProjectionMapper(new SystemTableClientClock());
                    PlayerTableViewState view = mapper.Project(coordinator.Current);
                    PlayerLegalActionState? tsumo = null;
                    if (view.Own?.Decision != null)
                    {
                        for (int candidateIndex = 0; candidateIndex < view.Own.Decision.Candidates.Count; candidateIndex++)
                        {
                            if (view.Own.Decision.Candidates[candidateIndex].Action == PlayerActionKind.DeclareTsumo)
                            {
                                tsumo = view.Own.Decision.Candidates[candidateIndex];
                                break;
                            }
                        }
                    }
                    if (tsumo == null)
                    {
                        failure = "LITE_DEALER_TSUMO_CANDIDATE_MISSING";
                        break;
                    }

                    string requestId = "lite-lifecycle-tsumo-" + Guid.NewGuid().ToString("N");
                    var actionObserver = new ConfirmedVisibleEventObserver(coordinator);
                    coordinator.ReceiptResolved += actionObserver.OnReceiptResolved;
                    var ownerContext = new TableCommandOwnerContext(new RequestId(requestId),
                        new RequestScopeId(view.Identity.ScopeId), new StateVersion(view.Identity.StateVersion),
                        new OwnerEpoch(view.Identity.OwnerEpoch));
                    TableCommandIntent intent = new TableCommandIntentFactory(new SystemTableClientClock())
                        .CreateSubmitAction(view, tsumo, ownerContext);
                    actionObserver.BeginAction(coordinator.Current, requestId, view.Identity.ScopeId, tsumo.Action);
                    Task<CommandSubmission> submit = coordinator.SubmitAsync(intent.Command, CancellationToken.None);
                    float actionDeadline = Time.realtimeSinceStartup + 15f;
                    while (!submit.IsCompleted && Time.realtimeSinceStartup < actionDeadline) yield return null;
                    if (!submit.IsCompleted || submit.IsFaulted || submit.IsCanceled || !submit.Result.Sent)
                    {
                        coordinator.ReceiptResolved -= actionObserver.OnReceiptResolved;
                        failure = "LITE_DEALER_TSUMO_SUBMIT_FAILED";
                        break;
                    }

                    ConfirmedVisibleActionEvent? confirmed = null;
                    while (confirmed == null && Time.realtimeSinceStartup < actionDeadline)
                    {
                        confirmed = actionObserver.TryGetConfirmation();
                        yield return null;
                    }
                    coordinator.ReceiptResolved -= actionObserver.OnReceiptResolved;
                    if (confirmed == null || confirmed.Event.Type != ProtocolEventType.TsumoWin)
                    {
                        failure = "LITE_DEALER_TSUMO_NOT_CONFIRMED";
                        break;
                    }
                    PlayerTableViewState settledView = mapper.Project(coordinator.Current);
                    if (settledView.Board.Phase != PlayerGamePhase.RoundEnd ||
                        !string.Equals(settledView.Board.SettlementRoundId, round, StringComparison.Ordinal))
                    {
                        failure = "LITE_DEALER_TSUMO_SETTLEMENT_MISSING";
                        break;
                    }
                    evidence.acceptedActionRequestId = requestId;
                    evidence.acceptedActionEvent = confirmed.Event.Type.ToString();
                    evidence.settlementRoundId = settledView.Board.SettlementRoundId;
                }

                Task<bool> close = app.Router.ReturnToMenuLiteAsync();
                deadline = Time.realtimeSinceStartup + 15f;
                while (!close.IsCompleted && Time.realtimeSinceStartup < deadline) yield return null;
                if (!close.IsCompleted || close.IsFaulted || !close.Result || factory.IsRoomOpen || app.Composition.SessionCoordinator != null)
                {
                    failure = "LITE_CLOSE_FAILED_" + scenario;
                    break;
                }
            }
            if (failure.Length == 0 && (new HashSet<string>(rooms).Count != sequence.Length ||
                new HashSet<string>(rounds).Count != sequence.Length || new HashSet<string>(scopes).Count != sequence.Length ||
                new HashSet<long>(generations).Count != sequence.Length)) failure = "LITE_IDENTITY_REUSED";
            if (failure.Length == 0 && (evidence.acceptedActionEvent != ProtocolEventType.TsumoWin.ToString() ||
                string.IsNullOrWhiteSpace(evidence.acceptedActionRequestId) || string.IsNullOrWhiteSpace(evidence.settlementRoundId)))
                failure = "LITE_REAL_ACTION_SETTLEMENT_NOT_OBSERVED";
            evidence.status = failure.Length == 0 ? "PASS" : "FAIL";
            evidence.failure = failure;
            evidence.cases = cases.ToArray();
            evidence.rooms = rooms.ToArray();
            evidence.rounds = rounds.ToArray();
            evidence.scopes = scopes.ToArray();
            evidence.generations = generations.ToArray();
            evidence.roomClosed = factory == null || !factory.IsRoomOpen;
            string? root = LocalLiteRunContext.RunRoot;
            if (!string.IsNullOrWhiteSpace(root))
            {
                try { File.WriteAllText(Path.Combine(root, "lifecycle-matrix.json"), JsonUtility.ToJson(evidence, true) + "\n"); }
                catch (Exception ex) { failure = "LITE_EVIDENCE_WRITE_FAILED_" + ex.GetType().Name; evidence.status = "FAIL"; evidence.failure = failure; }
            }
            if (failure.Length == 0) Debug.Log("LOCAL_LITE_LIFECYCLE_PASS: count=" + cases.Count);
            else Debug.LogError("LOCAL_LITE_LIFECYCLE_FAILED: " + failure);
            if (app != null)
            {
                Task<ShutdownResult> shutdown = app.Composition.ShutdownAsync("APP_QUIT");
                float shutdownDeadline = Time.realtimeSinceStartup + 10f;
                while (!shutdown.IsCompleted && Time.realtimeSinceStartup < shutdownDeadline) yield return null;
                evidence.roomClosed = factory == null || !factory.IsRoomOpen;
                if (!evidence.roomClosed) { evidence.status = "FAIL"; evidence.failure = "LITE_QUIT_CLOSE_FAILED"; }
                if (!string.IsNullOrWhiteSpace(root))
                {
                    try { File.WriteAllText(Path.Combine(root, "lifecycle-matrix.json"), JsonUtility.ToJson(evidence, true) + "\n"); }
                    catch { }
                }
            }
            Application.Quit(evidence.status == "PASS" && evidence.roomClosed ? 0 : 1);
        }

        private static void ApplyLocalLiteCommandLineOverrides(string[] args, AppConfig config)
        {
            bool isVerifyEntrypoint = TryGetArg(args, "-local-lite-l1-verify", out string? verifyDir) &&
                                      !string.IsNullOrWhiteSpace(verifyDir);
            config.localLiteValidationMode = isVerifyEntrypoint;

            if (HasArg(args, "-local-lite-l1"))
            {
                config.enableLocalLiteL1 = true;
                if (isVerifyEntrypoint) config.localLiteCaptureTelemetry = true;
            }
            if (TryGetArg(args, "-local-lite-l1-dir", out string? l1Dir) && !string.IsNullOrWhiteSpace(l1Dir))
            {
                config.localLiteL1ModelDir = l1Dir;
            }
            if (TryGetArg(args, "-local-lite-l1-version", out string? l1Version) && !string.IsNullOrWhiteSpace(l1Version))
            {
                config.localLiteL1ExpectedModelVersion = l1Version;
            }
            if (TryGetArg(args, "-local-lite-l1-backend", out string? l1Backend) && !string.IsNullOrWhiteSpace(l1Backend))
            {
                config.localLiteL1Backend = l1Backend;
            }
            if (TryGetArg(args, "-local-lite-l1-soft-budget-ms", out string? budgetStr) &&
                double.TryParse(budgetStr, NumberStyles.Float, CultureInfo.InvariantCulture, out double budget) &&
                budget > 0.0)
            {
                config.localLiteL1MaxSoftBudgetMs = budget;
            }
            if (TryGetArg(args, "-local-lite-l1-submit-reserve-ms", out string? reserveStr) &&
                double.TryParse(reserveStr, NumberStyles.Float, CultureInfo.InvariantCulture, out double reserve) &&
                reserve >= 0.0)
            {
                config.localLiteL1SubmitReserveMs = reserve;
            }

            if (!isVerifyEntrypoint)
            {
                if (HasArg(args, "-local-lite-seed") ||
                    HasArg(args, "-local-lite-l1-inject-timeout-count") ||
                    HasArg(args, "-local-lite-l1-inject-timeout-delay-ms"))
                {
                    Debug.LogWarning("LOCAL_LITE_VERIFY_ONLY_FLAGS_IGNORED: validation seed/fault flags require explicit -local-lite-l1-verify entrypoint.");
                }
                return;
            }

            if (HasArg(args, "-local-lite-telemetry"))
            {
                config.localLiteCaptureTelemetry = true;
            }
            if (TryGetArg(args, "-local-lite-seed", out string? seedStr) &&
                ulong.TryParse(seedStr, NumberStyles.Integer, CultureInfo.InvariantCulture, out ulong seed))
            {
                config.hasLocalLiteSeed = true;
                config.localLiteSeed = seed;
            }
            if (TryGetArg(args, "-local-lite-l1-inject-timeout-count", out string? timeoutCountStr) &&
                int.TryParse(timeoutCountStr, NumberStyles.Integer, CultureInfo.InvariantCulture, out int timeoutCount) &&
                timeoutCount >= 0)
            {
                config.localLiteL1InjectTimeoutCount = timeoutCount;
            }
            if (TryGetArg(args, "-local-lite-l1-inject-timeout-delay-ms", out string? timeoutDelayStr) &&
                int.TryParse(timeoutDelayStr, NumberStyles.Integer, CultureInfo.InvariantCulture, out int timeoutDelay) &&
                timeoutDelay >= 0)
            {
                config.localLiteL1InjectTimeoutDelayMs = timeoutDelay;
            }
        }

        private static bool HasArg(string[] args, string key)
        {
            for (int i = 0; i < args.Length; i++)
            {
                if (string.Equals(args[i], key, StringComparison.Ordinal)) return true;
            }
            return false;
        }

        private static bool TryGetArg(string[] args, string key, out string? value)
        {
            for (int i = 0; i + 1 < args.Length; i++)
            {
                if (string.Equals(args[i], key, StringComparison.Ordinal))
                {
                    value = args[i + 1];
                    return true;
                }
            }
            value = null;
            return false;
        }

        private static int ParseIntArg(string[] args, string key, int defaultValue)
        {
            if (TryGetArg(args, key, out string? raw) &&
                int.TryParse(raw, NumberStyles.Integer, CultureInfo.InvariantCulture, out int parsed))
            {
                return parsed;
            }
            return defaultValue;
        }

        public sealed class L1VerifyRoundRecord
        {
            public int RoundIndex;
            public string RoomId = string.Empty;
            public string RoundId = string.Empty;
            public string ScopeId = string.Empty;
            public string OpeningFactsDigest = string.Empty;
            public long SessionGeneration;
            public double RoomOpenToReadyMs;
            public int HumanActionsSubmitted;
            public int HumanActionsAccepted;
            public int HumanActionsRejected;
            public bool RoomClosedCleanly;
            public bool SessionDisposed;
            public LocalLiteL1ConservationSnapshot Conservation = new LocalLiteL1ConservationSnapshot();
            public LocalLiteL1RoomDiagnosticsSnapshot Diagnostics = new LocalLiteL1RoomDiagnosticsSnapshot();
        }

        private IEnumerator RunLocalLiteL1VerifySequence(string outDir, int requestedRounds)
        {
            int rounds = Math.Max(1, requestedRounds);
            string fullOutDir;
            try
            {
                if (string.IsNullOrWhiteSpace(outDir)) throw new ArgumentException("Verify output directory is required.");
                fullOutDir = Path.GetFullPath(outDir);
                if (Directory.Exists(fullOutDir) && Directory.GetFileSystemEntries(fullOutDir).Length > 0)
                {
                    Debug.LogError("LOCAL_LITE_L1_VERIFY_REFUSED_NONEMPTY_DIR: " + fullOutDir);
                    Application.Quit(2);
                    yield break;
                }
                Directory.CreateDirectory(fullOutDir);
            }
            catch (Exception ex)
            {
                Debug.LogError("LOCAL_LITE_L1_VERIFY_DIR_FAILED: " + ex.GetType().Name + ": " + ex.Message);
                Application.Quit(2);
                yield break;
            }

            AppRoot? app = AppRoot.Instance;
            LocalTableChannelFactory? factory = app?.Composition.ChannelFactory as LocalTableChannelFactory;
            string failure = app == null || factory == null || !app.Composition.Config.localLiteMode
                ? "LITE_PLAYER_CONTEXT_UNAVAILABLE"
                : string.Empty;

            var roundRecords = new List<L1VerifyRoundRecord>();
            var allTimingSamples = new List<LocalLiteL1TimingSample>();
            var frameMsList = new List<double>();
            int gcGen0Before = GC.CollectionCount(0);
            int gcGen1Before = GC.CollectionCount(1);
            int gcGen2Before = GC.CollectionCount(2);
            long memBeforeBytes = GC.GetTotalMemory(false);

            for (int r = 0; r < rounds && failure.Length == 0; r++)
            {
                var roundRecord = new L1VerifyRoundRecord { RoundIndex = r + 1 };
                float openStart = Time.realtimeSinceStartup;
                Task<LocalGameStartResult> start = app!.Router.StartLocalGameAsync(null, "player");
                float deadline = Time.realtimeSinceStartup + 60f;
                while (!start.IsCompleted && Time.realtimeSinceStartup < deadline) yield return null;
                if (!start.IsCompleted || start.IsFaulted || start.Result.Status != LocalGameStartStatus.Started)
                {
                    failure = "LITE_L1_START_FAILED_R" + (r + 1);
                    break;
                }

                SessionCoordinator? coordinator = app.Composition.SessionCoordinator;
                while ((coordinator == null || coordinator.Current.State != TableConnectionState.Ready ||
                        coordinator.Current.PlayerSnapshot == null || coordinator.Current.Binding == null) &&
                       Time.realtimeSinceStartup < deadline)
                {
                    yield return null;
                    coordinator = app.Composition.SessionCoordinator;
                }

                if (coordinator?.Current.PlayerSnapshot == null || coordinator.Current.Binding == null)
                {
                    failure = "LITE_L1_SESSION_NOT_READY_R" + (r + 1);
                    break;
                }

                roundRecord.RoomOpenToReadyMs = (Time.realtimeSinceStartup - openStart) * 1000.0;
                roundRecord.RoomId = factory!.RoomId;
                roundRecord.RoundId = coordinator.Current.PlayerSnapshot.RoundId;
                roundRecord.ScopeId = coordinator.Current.Binding.ScopeId;
                roundRecord.SessionGeneration = coordinator.Generation;

                var mapper = new PlayerTableProjectionMapper(new SystemTableClientClock());
                var intentFactory = new TableCommandIntentFactory(new SystemTableClientClock());
                PlayerTableViewState openingView = mapper.Project(coordinator.Current);
                roundRecord.OpeningFactsDigest = ComputeOpeningFactsDigest(openingView);
                string? lastSubmittedDecisionKey = null;
                float roundDeadline = Time.realtimeSinceStartup + 120f;
                bool roundEnded = false;

                while (!roundEnded && Time.realtimeSinceStartup < roundDeadline)
                {
                    frameMsList.Add(Time.unscaledDeltaTime * 1000.0);
                    PlayerTableViewState view = mapper.Project(coordinator.Current);
                    if (view.Board.Phase == PlayerGamePhase.RoundEnd)
                    {
                        roundEnded = true;
                        break;
                    }

                    if (view.Own?.Decision != null && view.Own.Decision.Candidates.Count > 0)
                    {
                        string decisionKey = view.Identity.RoundId + "|" + view.Own.Decision.DecisionId + "|" + view.Identity.StateVersion;
                        if (!string.Equals(decisionKey, lastSubmittedDecisionKey, StringComparison.Ordinal))
                        {
                            lastSubmittedDecisionKey = decisionKey;
                            PlayerLegalActionState chosen = SelectSafeVerifyAction(view.Own.Decision.Candidates);
                            string reqId = "l1-verify-r" + (r + 1) + "-" + roundRecord.HumanActionsSubmitted + "-" + Guid.NewGuid().ToString("N");
                            var owner = new TableCommandOwnerContext(
                                new RequestId(reqId),
                                new RequestScopeId(view.Identity.ScopeId),
                                new StateVersion(view.Identity.StateVersion),
                                new OwnerEpoch(view.Identity.OwnerEpoch));
                            TableCommandIntent intent = intentFactory.CreateSubmitAction(view, chosen, owner);

                            ReceiptStatus? resolvedReceipt = null;
                            void OnReceipt(object? s, TableReceiptResolvedEventArgs e)
                            {
                                if (string.Equals(e.Command.RequestId, reqId, StringComparison.Ordinal))
                                {
                                    resolvedReceipt = e.Resolution.ReceiptStatus;
                                }
                            }
                            coordinator.ReceiptResolved += OnReceipt;
                            try
                            {
                                ulong verBefore = coordinator.Current.PlayerSnapshot?.StateVersion ?? 0UL;
                                Task<CommandSubmission> submit = coordinator.SubmitAsync(intent.Command, CancellationToken.None);
                                float subDeadline = Time.realtimeSinceStartup + 10f;
                                while (!submit.IsCompleted && Time.realtimeSinceStartup < subDeadline)
                                {
                                    frameMsList.Add(Time.unscaledDeltaTime * 1000.0);
                                    yield return null;
                                }
                                if (!submit.IsCompleted || submit.IsFaulted || !submit.Result.Sent)
                                {
                                    failure = "LITE_L1_HUMAN_SUBMIT_FAILED_R" + (r + 1);
                                    break;
                                }
                                roundRecord.HumanActionsSubmitted++;

                                float ackDeadline = Time.realtimeSinceStartup + 15f;
                                while (resolvedReceipt == null &&
                                       Time.realtimeSinceStartup < ackDeadline)
                                {
                                    ulong verNow = coordinator.Current.PlayerSnapshot?.StateVersion ?? 0UL;
                                    PlayerTableViewState curView = mapper.Project(coordinator.Current);
                                    if (curView.Board.Phase == PlayerGamePhase.RoundEnd || verNow > verBefore)
                                    {
                                        break;
                                    }
                                    frameMsList.Add(Time.unscaledDeltaTime * 1000.0);
                                    yield return null;
                                }
                                if (resolvedReceipt == ReceiptStatus.Rejected)
                                {
                                    roundRecord.HumanActionsRejected++;
                                }
                                else if (resolvedReceipt == ReceiptStatus.Applied)
                                {
                                    roundRecord.HumanActionsAccepted++;
                                }
                            }
                            finally
                            {
                                coordinator.ReceiptResolved -= OnReceipt;
                            }
                            if (failure.Length > 0) break;
                            continue;
                        }
                    }

                    yield return null;
                }

                if (failure.Length == 0 && !roundEnded)
                {
                    failure = "LITE_L1_ROUND_TIMEOUT_R" + (r + 1);
                }

                if (failure.Length == 0)
                {
                    using var consCts = new CancellationTokenSource(TimeSpan.FromSeconds(10));
                    Task<LocalLiteL1ConservationSnapshot> consTask = factory.CaptureRoundConservationAsync(consCts.Token);
                    float consDeadline = Time.realtimeSinceStartup + 12f;
                    while (!consTask.IsCompleted && Time.realtimeSinceStartup < consDeadline) yield return null;
                    if (!consTask.IsCompleted || consTask.IsFaulted)
                    {
                        failure = "LITE_L1_CONSERVATION_CAPTURE_FAILED_R" + (r + 1);
                    }
                    else
                    {
                        roundRecord.Conservation = consTask.Result;
                        if (!roundRecord.Conservation.Passed)
                        {
                            failure = "LITE_L1_CONSERVATION_FAILED_R" + (r + 1) + ":" + roundRecord.Conservation.Error;
                        }
                    }
                }

                LocalLiteL1RoomDiagnosticsSnapshot openSnap = factory.GetActiveOrLastL1Diagnostics();
                LocalLiteL1TimingSample[] roundSamples = factory.GetActiveOrLastL1TimingSamples();
                allTimingSamples.AddRange(roundSamples);

                Task<bool> close = app.Router.ReturnToMenuLiteAsync();
                float closeDeadline = Time.realtimeSinceStartup + 15f;
                while (!close.IsCompleted && Time.realtimeSinceStartup < closeDeadline) yield return null;
                roundRecord.RoomClosedCleanly = close.IsCompleted && !close.IsFaulted && close.Result &&
                                                !factory.IsRoomOpen && app.Composition.SessionCoordinator == null;
                LocalLiteL1RoomDiagnosticsSnapshot postCloseSnap = factory.GetActiveOrLastL1Diagnostics();
                roundRecord.SessionDisposed = postCloseSnap.SessionDisposed;
                roundRecord.Diagnostics = openSnap;
                roundRecords.Add(roundRecord);

                if (failure.Length == 0 &&
                    !IsValidOpaqueIdentity(roundRecord.RoomId, roundRecord.RoundId, roundRecord.ScopeId))
                {
                    failure = "LITE_L1_INVALID_OPAQUE_IDENTITY_R" + (r + 1);
                }

                if (failure.Length == 0 && !roundRecord.RoomClosedCleanly)
                {
                    failure = "LITE_L1_CLOSE_FAILED_R" + (r + 1);
                }
                if (failure.Length == 0 && openSnap.L1Loaded && !roundRecord.SessionDisposed)
                {
                    failure = "LITE_L1_SESSION_NOT_DISPOSED_R" + (r + 1);
                }
            }

            int gcGen0Delta = GC.CollectionCount(0) - gcGen0Before;
            int gcGen1Delta = GC.CollectionCount(1) - gcGen1Before;
            int gcGen2Delta = GC.CollectionCount(2) - gcGen2Before;
            long memDeltaBytes = GC.GetTotalMemory(false) - memBeforeBytes;

            if (app != null)
            {
                Task<ShutdownResult> shutdown = app.Composition.ShutdownAsync("APP_QUIT");
                float shutdownDeadline = Time.realtimeSinceStartup + 10f;
                while (!shutdown.IsCompleted && Time.realtimeSinceStartup < shutdownDeadline) yield return null;
                if (factory != null && factory.IsRoomOpen && failure.Length == 0)
                {
                    failure = "LITE_L1_QUIT_CLOSE_FAILED";
                }
            }

            string verifyJsonPath = Path.Combine(fullOutDir, "local-lite-l1-verify.json");
            string timingsPath = Path.Combine(fullOutDir, "local-lite-l1-timings.jsonl");
            string statusPath = Path.Combine(fullOutDir, "status.txt");
            string shaPath = Path.Combine(fullOutDir, "sha256.txt");

            var timingsSb = new StringBuilder();
            for (int i = 0; i < allTimingSamples.Count; i++)
            {
                timingsSb.AppendLine(LocalLiteL1Json.SerializeTimingSample(allTimingSamples[i]));
            }
            File.WriteAllText(timingsPath, timingsSb.ToString(), new UTF8Encoding(false));

            string jsonBody = BuildLocalLiteL1VerifyJson(
                failure,
                rounds,
                app?.Composition.Config ?? _config,
                roundRecords,
                allTimingSamples,
                frameMsList,
                gcGen0Delta,
                gcGen1Delta,
                gcGen2Delta,
                memDeltaBytes);
            File.WriteAllText(verifyJsonPath, jsonBody + "\n", new UTF8Encoding(false));

            string finalStatus = failure.Length == 0 ? "PASS" : "FAIL";
            File.WriteAllText(
                statusPath,
                $"status={finalStatus}\nfailure={failure}\nroundsCompleted={roundRecords.Count}\ntimingSamples={allTimingSamples.Count}\n",
                new UTF8Encoding(false));

            string shaText =
                $"{ComputeFileSha256(verifyJsonPath)} *local-lite-l1-verify.json\n" +
                $"{ComputeFileSha256(timingsPath)} *local-lite-l1-timings.jsonl\n" +
                $"{ComputeFileSha256(statusPath)} *status.txt\n";
            File.WriteAllText(shaPath, shaText, new UTF8Encoding(false));

            if (failure.Length == 0) Debug.Log("LOCAL_LITE_L1_VERIFY_PASS: out=" + fullOutDir + " rounds=" + roundRecords.Count + " samples=" + allTimingSamples.Count);
            else Debug.LogError("LOCAL_LITE_L1_VERIFY_FAILED: " + failure + " out=" + fullOutDir);

            Application.Quit(failure.Length == 0 ? 0 : 1);
        }

        private static PlayerLegalActionState SelectSafeVerifyAction(IReadOnlyList<PlayerLegalActionState> candidates)
        {
            for (int i = 0; i < candidates.Count; i++)
                if (candidates[i].Action == PlayerActionKind.DeclareTsumo || candidates[i].Action == PlayerActionKind.DeclareRon)
                    return candidates[i];
            for (int i = 0; i < candidates.Count; i++)
                if (candidates[i].Action == PlayerActionKind.Pass)
                    return candidates[i];
            for (int i = 0; i < candidates.Count; i++)
                if (candidates[i].Action == PlayerActionKind.DrawTile)
                    return candidates[i];
            for (int i = 0; i < candidates.Count; i++)
                if (candidates[i].Action == PlayerActionKind.DiscardTile)
                    return candidates[i];
            return candidates[0];
        }

        public static string BuildLocalLiteL1VerifyJson(
            string failure,
            int requestedRounds,
            AppConfig config,
            IReadOnlyList<L1VerifyRoundRecord> rounds,
            IReadOnlyList<LocalLiteL1TimingSample> allSamples,
            IReadOnlyList<double> frameMsList,
            int gcGen0Delta,
            int gcGen1Delta,
            int gcGen2Delta,
            long memDeltaBytes)
        {
            var frozenModelAll = new List<double>();
            var frozenModelSteadyPostFirst = new List<double>();
            var frozenFallbackAll = new List<double>();
            var frozenCombinedAll = new List<double>();
            var frozenCombinedPostFirst = new List<double>();
            var sentisFwdAll = new List<double>();
            var dispatchWaitAll = new List<double>();
            var encodeAll = new List<double>();
            var decodeAll = new List<double>();
            var captureAll = new List<double>();
            var prePersistAll = new List<double>();
            var revalidateAll = new List<double>();
            var authSubmitAll = new List<double>();
            var postPersistAll = new List<double>();
            var totalWallAll = new List<double>();
            var commitMarginAll = new List<double>();
            var acceptMarginAllAccepted = new List<double>();
            var commitMarginModelAccepted = new List<double>();
            var acceptMarginModelAccepted = new List<double>();
            var attemptMarginRejected = new List<double>();
            var roomOpenToReadyAll = new List<double>();
            var coldTotalAll = new List<double>();
            var warmup5All = new List<double>();
            LocalLiteL1TimingSample? firstWindowSample = allSamples.Count > 0 ? allSamples[0] : null;
            double? req1FrozenToCandidateMs = firstWindowSample?.FrozenToSelectedCandidateMs;
            double? req1TotalWindowWallMs = firstWindowSample?.TotalWindowWallMs;

            long totalModelSelected = 0;
            long totalModelAccepted = 0;
            long totalFallback = 0;
            long totalFallbackAccepted = 0;
            long totalBasic = 0;
            long totalBasicAccepted = 0;
            long totalOtherPolicy = 0;
            long totalPreSubmitInvalidated = 0;
            long totalSubmittedRejected = 0;
            long deadlineApplicableCount = 0;
            long noDeadlineCount = 0;
            long deadlineInvalidatedCount = 0;
            long deadlineFallbackCount = 0;
            long deadlineModelAcceptedCount = 0;
            long deadlineAllCommittedCount = 0;
            long deadlineAllAcceptedCount = 0;
            long deadlineAttemptRejectedCount = 0;
            long totalSchedReq = 0;
            long totalSchedSucceeded = 0;
            long totalSchedSoftTimeout = 0;
            long totalSchedLateDiscarded = 0;
            long totalSchedInvalidatedDiscarded = 0;
            long totalSchedAuthDeadline = 0;
            long totalSchedStaleRejected = 0;
            long totalSchedEncFallback = 0;
            long totalSchedBackendFallback = 0;
            long totalSchedInvalidOutputFallback = 0;
            long totalSchedBudgetSkipped = 0;
            long totalSchedBreakerTrips = 0;
            long totalFaultLateObserved = 0;
            long totalTickTimeoutDefaults = 0;
            long totalStrategyFallbackEvents = 0;

            for (int i = 0; i < allSamples.Count; i++)
            {
                LocalLiteL1TimingSample s = allSamples[i];
                captureAll.Add(s.TableActorCaptureMs);
                totalWallAll.Add(s.TotalWindowWallMs);
                bool submittedToActor = s.SubmittedToActor || s.SubmitStartClockMs.HasValue;
                bool isPreSubmitInvalidated = !submittedToActor && !s.AuthoritativeAccepted;
                bool isSubmittedRejected = submittedToActor && !s.AuthoritativeAccepted;
                if (isPreSubmitInvalidated) totalPreSubmitInvalidated++;
                if (isSubmittedRejected) totalSubmittedRejected++;

                bool hasDeadline = s.HasEffectiveDeadline && s.EffectiveDeadlineMillis.HasValue;
                if (hasDeadline)
                {
                    deadlineApplicableCount++;
                    if (isPreSubmitInvalidated ||
                        string.Equals(s.PolicyKind, "invalidated", StringComparison.Ordinal) ||
                        s.IsAuthoritativeTimeout)
                    {
                        deadlineInvalidatedCount++;
                    }
                    if (s.IsFallback)
                    {
                        deadlineFallbackCount++;
                    }
                    if (submittedToActor && s.CommitDeadlineMarginMs.HasValue)
                    {
                        deadlineAllCommittedCount++;
                        commitMarginAll.Add(s.CommitDeadlineMarginMs.Value);
                    }
                    if (s.AuthoritativeAccepted && s.AcceptDeadlineMarginMs.HasValue)
                    {
                        deadlineAllAcceptedCount++;
                        acceptMarginAllAccepted.Add(s.AcceptDeadlineMarginMs.Value);
                    }
                    else if (isSubmittedRejected && s.AcceptDeadlineMarginMs.HasValue)
                    {
                        deadlineAttemptRejectedCount++;
                        attemptMarginRejected.Add(s.AcceptDeadlineMarginMs.Value);
                    }

                    if (string.Equals(s.PolicyKind, "model", StringComparison.Ordinal) &&
                        s.AuthoritativeAccepted)
                    {
                        deadlineModelAcceptedCount++;
                        if (s.CommitDeadlineMarginMs.HasValue)
                            commitMarginModelAccepted.Add(s.CommitDeadlineMarginMs.Value);
                        if (s.AcceptDeadlineMarginMs.HasValue)
                            acceptMarginModelAccepted.Add(s.AcceptDeadlineMarginMs.Value);
                    }
                }
                else
                {
                    noDeadlineCount++;
                }

                if (string.Equals(s.PolicyKind, "model", StringComparison.Ordinal))
                {
                    totalModelSelected++;
                    if (s.AuthoritativeAccepted) totalModelAccepted++;
                    frozenModelAll.Add(s.FrozenToSelectedCandidateMs);
                    frozenCombinedAll.Add(s.FrozenToSelectedCandidateMs);
                    if (i > 0)
                    {
                        frozenModelSteadyPostFirst.Add(s.FrozenToSelectedCandidateMs);
                        frozenCombinedPostFirst.Add(s.FrozenToSelectedCandidateMs);
                    }
                    sentisFwdAll.Add(s.SentisExecuteWithUploadReadbackMs);
                    dispatchWaitAll.Add(s.SyncDispatchWaitMs);
                    encodeAll.Add(s.EncodeMs);
                    decodeAll.Add(s.DecodeAndResolveMs);
                    prePersistAll.Add(s.PreSubmitPersistMs);
                    revalidateAll.Add(s.RevalidateMs);
                    authSubmitAll.Add(s.AuthoritativeSubmitMs);
                    postPersistAll.Add(s.PostSubmitPersistMs);
                }
                else if (string.Equals(s.PolicyKind, "fallback", StringComparison.Ordinal))
                {
                    totalFallback++;
                    if (s.AuthoritativeAccepted) totalFallbackAccepted++;
                    frozenFallbackAll.Add(s.FrozenToSelectedCandidateMs);
                    frozenCombinedAll.Add(s.FrozenToSelectedCandidateMs);
                    if (i > 0) frozenCombinedPostFirst.Add(s.FrozenToSelectedCandidateMs);
                    prePersistAll.Add(s.PreSubmitPersistMs);
                    revalidateAll.Add(s.RevalidateMs);
                    authSubmitAll.Add(s.AuthoritativeSubmitMs);
                    postPersistAll.Add(s.PostSubmitPersistMs);
                }
                else if (string.Equals(s.PolicyKind, "basic", StringComparison.Ordinal) ||
                         string.Equals(s.PolicyKind, "degraded_basic", StringComparison.Ordinal))
                {
                    totalBasic++;
                    if (s.AuthoritativeAccepted) totalBasicAccepted++;
                    authSubmitAll.Add(s.AuthoritativeSubmitMs);
                }
                else
                {
                    totalOtherPolicy++;
                    authSubmitAll.Add(s.AuthoritativeSubmitMs);
                }
            }

            for (int i = 0; i < rounds.Count; i++)
            {
                L1VerifyRoundRecord rr = rounds[i];
                roomOpenToReadyAll.Add(rr.RoomOpenToReadyMs);
                LocalLiteL1RoomDiagnosticsSnapshot d = rr.Diagnostics;
                if (d.L1Loaded)
                {
                    coldTotalAll.Add(d.ColdTotalMs);
                    warmup5All.Add(d.Warmup5SamplesMs);
                }
                totalSchedReq += d.SchedulerTotalRequests;
                totalSchedSucceeded += d.SchedulerModelSucceededCount;
                totalSchedSoftTimeout += d.SchedulerSoftTimeoutCount;
                totalSchedLateDiscarded += d.SchedulerLateResultDiscardedCount;
                totalSchedInvalidatedDiscarded += d.SchedulerInvalidatedResultDiscardedCount;
                totalSchedAuthDeadline += d.SchedulerAuthoritativeDeadlineReachedCount;
                totalSchedStaleRejected += d.SchedulerStaleWindowRejectedCount;
                totalSchedEncFallback += d.SchedulerEncodingFallbackCount;
                totalSchedBackendFallback += d.SchedulerBackendErrorFallbackCount;
                totalSchedInvalidOutputFallback += d.SchedulerInvalidOutputFallbackCount;
                totalSchedBudgetSkipped += d.SchedulerBudgetSkippedCount;
                totalSchedBreakerTrips += d.SchedulerCircuitBreakerTripsCount;
                totalFaultLateObserved += d.FaultInjectedLateCompletionsObserved;
                totalTickTimeoutDefaults += d.TelemetryTickTimeoutDefaults;
                totalStrategyFallbackEvents += d.TelemetryStrategyFallbackEvents;
            }

            double aiWindows = totalModelSelected + totalFallback + totalBasic + totalOtherPolicy;
            double fallbackRate = aiWindows > 0 ? totalFallback / aiWindows : 0.0;
            long totalNonAccepted = totalPreSubmitInvalidated + totalSubmittedRejected;

            var sb = new StringBuilder(8192);
            sb.Append("{\"status\":"); LocalLiteL1Json.AppendQuoted(sb, failure.Length == 0 ? "PASS" : "FAIL");
            sb.Append(",\"failure\":"); LocalLiteL1Json.AppendQuoted(sb, failure);
            sb.Append(",\"requestedRounds\":").Append(requestedRounds);
            sb.Append(",\"completedRounds\":").Append(rounds.Count);
            sb.Append(",\"config\":{\"localLiteMode\":"); LocalLiteL1Json.AppendBool(sb, config.localLiteMode);
            sb.Append(",\"enableLocalLiteL1\":"); LocalLiteL1Json.AppendBool(sb, config.enableLocalLiteL1);
            sb.Append(",\"localLiteL1ModelDir\":"); LocalLiteL1Json.AppendQuoted(sb, config.localLiteL1ModelDir);
            sb.Append(",\"expectedModelVersion\":"); LocalLiteL1Json.AppendQuoted(sb, config.localLiteL1ExpectedModelVersion);
            sb.Append(",\"maxSoftBudgetMs\":"); LocalLiteL1Json.AppendDouble(sb, config.localLiteL1MaxSoftBudgetMs);
            sb.Append(",\"submitReserveMs\":"); LocalLiteL1Json.AppendDouble(sb, config.localLiteL1SubmitReserveMs);
            sb.Append(",\"hasLocalLiteSeed\":"); LocalLiteL1Json.AppendBool(sb, config.hasLocalLiteSeed);
            sb.Append(",\"localLiteSeed\":").Append(config.localLiteSeed);
            sb.Append(",\"injectTimeoutCount\":").Append(config.localLiteL1InjectTimeoutCount);
            sb.Append(",\"injectTimeoutDelayMs\":").Append(config.localLiteL1InjectTimeoutDelayMs);
            sb.Append('}');
            sb.Append(",\"aggregate\":{\"totalTimingSamples\":").Append(allSamples.Count);
            sb.Append(",\"modelSelectedCount\":").Append(totalModelSelected);
            sb.Append(",\"modelAuthoritativeAcceptedCount\":").Append(totalModelAccepted);
            sb.Append(",\"fallbackCount\":").Append(totalFallback);
            sb.Append(",\"fallbackAcceptedCount\":").Append(totalFallbackAccepted);
            sb.Append(",\"basicCount\":").Append(totalBasic);
            sb.Append(",\"basicAcceptedCount\":").Append(totalBasicAccepted);
            sb.Append(",\"otherPolicyCount\":").Append(totalOtherPolicy);
            sb.Append(",\"preSubmitInvalidatedCount\":").Append(totalPreSubmitInvalidated);
            sb.Append(",\"submittedRejectedCount\":").Append(totalSubmittedRejected);
            sb.Append(",\"rejectedCount\":").Append(totalSubmittedRejected);
            sb.Append(",\"nonAcceptedCount\":").Append(totalNonAccepted);
            sb.Append(",\"fallbackRate\":"); LocalLiteL1Json.AppendDouble(sb, fallbackRate);
            sb.Append(",\"schedulerTotalRequests\":").Append(totalSchedReq);
            sb.Append(",\"schedulerModelSucceededCount\":").Append(totalSchedSucceeded);
            sb.Append(",\"schedulerSoftTimeoutCount\":").Append(totalSchedSoftTimeout);
            sb.Append(",\"schedulerLateResultDiscardedCount\":").Append(totalSchedLateDiscarded);
            sb.Append(",\"schedulerInvalidatedResultDiscardedCount\":").Append(totalSchedInvalidatedDiscarded);
            sb.Append(",\"schedulerAuthoritativeDeadlineReachedCount\":").Append(totalSchedAuthDeadline);
            sb.Append(",\"schedulerStaleWindowRejectedCount\":").Append(totalSchedStaleRejected);
            sb.Append(",\"schedulerEncodingFallbackCount\":").Append(totalSchedEncFallback);
            sb.Append(",\"schedulerBackendErrorFallbackCount\":").Append(totalSchedBackendFallback);
            sb.Append(",\"schedulerInvalidOutputFallbackCount\":").Append(totalSchedInvalidOutputFallback);
            sb.Append(",\"schedulerBudgetSkippedCount\":").Append(totalSchedBudgetSkipped);
            sb.Append(",\"schedulerCircuitBreakerTripsCount\":").Append(totalSchedBreakerTrips);
            sb.Append(",\"faultInjectedLateCompletionsObserved\":").Append(totalFaultLateObserved);
            sb.Append(",\"telemetryStrategyFallbackEvents\":").Append(totalStrategyFallbackEvents);
            sb.Append(",\"telemetryTickTimeoutDefaults\":").Append(totalTickTimeoutDefaults);
            sb.Append(",\"frozenToCandidateModelAllStats\":"); LocalLiteL1Json.AppendPercentiles(sb, LocalLiteL1Runtime.ComputePercentiles(frozenModelAll));
            sb.Append(",\"frozenToCandidateModelPostFirstStats\":"); LocalLiteL1Json.AppendPercentiles(sb, LocalLiteL1Runtime.ComputePercentiles(frozenModelSteadyPostFirst));
            sb.Append(",\"frozenToCandidateFallbackStats\":"); LocalLiteL1Json.AppendPercentiles(sb, LocalLiteL1Runtime.ComputePercentiles(frozenFallbackAll));
            sb.Append(",\"frozenToCandidateAllWindowsStats\":"); LocalLiteL1Json.AppendPercentiles(sb, LocalLiteL1Runtime.ComputePercentiles(frozenCombinedAll));
            sb.Append(",\"frozenToCandidateAllWindowsPostFirstStats\":"); LocalLiteL1Json.AppendPercentiles(sb, LocalLiteL1Runtime.ComputePercentiles(frozenCombinedPostFirst));
            sb.Append(",\"sentisExecuteWithUploadReadbackStats\":"); LocalLiteL1Json.AppendPercentiles(sb, LocalLiteL1Runtime.ComputePercentiles(sentisFwdAll));
            sb.Append(",\"syncDispatchWaitStats\":"); LocalLiteL1Json.AppendPercentiles(sb, LocalLiteL1Runtime.ComputePercentiles(dispatchWaitAll));
            sb.Append(",\"encodeStats\":"); LocalLiteL1Json.AppendPercentiles(sb, LocalLiteL1Runtime.ComputePercentiles(encodeAll));
            sb.Append(",\"decodeStats\":"); LocalLiteL1Json.AppendPercentiles(sb, LocalLiteL1Runtime.ComputePercentiles(decodeAll));
            sb.Append(",\"tableActorCaptureStats\":"); LocalLiteL1Json.AppendPercentiles(sb, LocalLiteL1Runtime.ComputePercentiles(captureAll));
            sb.Append(",\"preSubmitPersistStats\":"); LocalLiteL1Json.AppendPercentiles(sb, LocalLiteL1Runtime.ComputePercentiles(prePersistAll));
            sb.Append(",\"revalidateStats\":"); LocalLiteL1Json.AppendPercentiles(sb, LocalLiteL1Runtime.ComputePercentiles(revalidateAll));
            sb.Append(",\"authoritativeSubmitStats\":"); LocalLiteL1Json.AppendPercentiles(sb, LocalLiteL1Runtime.ComputePercentiles(authSubmitAll));
            sb.Append(",\"postSubmitPersistStats\":"); LocalLiteL1Json.AppendPercentiles(sb, LocalLiteL1Runtime.ComputePercentiles(postPersistAll));
            sb.Append(",\"totalWindowWallStats\":"); LocalLiteL1Json.AppendPercentiles(sb, LocalLiteL1Runtime.ComputePercentiles(totalWallAll));
            sb.Append(",\"coldStartBreakdown\":{");
            sb.Append("\"roomOpenToReadyStats\":"); LocalLiteL1Json.AppendPercentiles(sb, LocalLiteL1Runtime.ComputePercentiles(roomOpenToReadyAll));
            sb.Append(",\"coldLoadAndSessionStats\":"); LocalLiteL1Json.AppendPercentiles(sb, LocalLiteL1Runtime.ComputePercentiles(coldTotalAll));
            sb.Append(",\"warmup5SamplesStats\":"); LocalLiteL1Json.AppendPercentiles(sb, LocalLiteL1Runtime.ComputePercentiles(warmup5All));
            sb.Append(",\"req1FrozenToCandidateMs\":");
            if (req1FrozenToCandidateMs.HasValue) LocalLiteL1Json.AppendDouble(sb, req1FrozenToCandidateMs.Value);
            else sb.Append("null");
            sb.Append(",\"req1TotalWindowWallMs\":");
            if (req1TotalWindowWallMs.HasValue) LocalLiteL1Json.AppendDouble(sb, req1TotalWindowWallMs.Value);
            else sb.Append("null");
            sb.Append(",\"firstWindow\":");
            if (firstWindowSample != null)
            {
                sb.Append('{');
                sb.Append("\"roundId\":"); LocalLiteL1Json.AppendQuoted(sb, firstWindowSample.RoundId);
                sb.Append(",\"seat\":").Append(firstWindowSample.Seat);
                sb.Append(",\"phase\":"); LocalLiteL1Json.AppendQuoted(sb, firstWindowSample.Phase);
                sb.Append(",\"stateVersion\":").Append(firstWindowSample.StateVersion);
                sb.Append(",\"decisionId\":"); LocalLiteL1Json.AppendQuoted(sb, firstWindowSample.DecisionId);
                sb.Append(",\"requestId\":"); LocalLiteL1Json.AppendQuoted(sb, firstWindowSample.RequestId);
                sb.Append(",\"policyKind\":"); LocalLiteL1Json.AppendQuoted(sb, firstWindowSample.PolicyKind);
                sb.Append(",\"isFallback\":"); LocalLiteL1Json.AppendBool(sb, firstWindowSample.IsFallback);
                sb.Append(",\"isSoftTimeout\":"); LocalLiteL1Json.AppendBool(sb, firstWindowSample.IsSoftTimeout);
                sb.Append(",\"reasonCode\":"); LocalLiteL1Json.AppendQuoted(sb, firstWindowSample.ReasonCode);
                sb.Append(",\"authoritativeAccepted\":"); LocalLiteL1Json.AppendBool(sb, firstWindowSample.AuthoritativeAccepted);
                sb.Append(",\"receiptStatus\":"); LocalLiteL1Json.AppendQuoted(sb, firstWindowSample.ReceiptStatus);
                sb.Append(",\"submittedToActor\":"); LocalLiteL1Json.AppendBool(sb, firstWindowSample.SubmittedToActor || firstWindowSample.SubmitStartClockMs.HasValue);
                sb.Append(",\"frozenToCandidateMs\":"); LocalLiteL1Json.AppendDouble(sb, firstWindowSample.FrozenToSelectedCandidateMs);
                sb.Append(",\"schedulerEvaluateMs\":"); LocalLiteL1Json.AppendDouble(sb, firstWindowSample.SchedulerEvaluateMs);
                sb.Append(",\"encodeMs\":"); LocalLiteL1Json.AppendDouble(sb, firstWindowSample.EncodeMs);
                sb.Append(",\"inferenceRunMs\":"); LocalLiteL1Json.AppendDouble(sb, firstWindowSample.InferenceRunMs);
                sb.Append(",\"totalWindowWallMs\":"); LocalLiteL1Json.AppendDouble(sb, firstWindowSample.TotalWindowWallMs);
                sb.Append('}');
            }
            else sb.Append("null");
            sb.Append('}');
            sb.Append(",\"deadlineAccounting\":{");
            sb.Append("\"clockSource\":\"TableClock.MonotonicMillis\"");
            sb.Append(",\"totalWindows\":").Append(allSamples.Count);
            sb.Append(",\"deadlineApplicableCount\":").Append(deadlineApplicableCount);
            sb.Append(",\"noDeadlineCount\":").Append(noDeadlineCount);
            sb.Append(",\"deadlineInvalidatedCount\":").Append(deadlineInvalidatedCount);
            sb.Append(",\"deadlineFallbackCount\":").Append(deadlineFallbackCount);
            sb.Append(",\"deadlineAllCommittedCount\":").Append(deadlineAllCommittedCount);
            sb.Append(",\"deadlineAllAcceptedCount\":").Append(deadlineAllAcceptedCount);
            sb.Append(",\"deadlineModelAcceptedCount\":").Append(deadlineModelAcceptedCount);
            sb.Append(",\"deadlineAttemptRejectedCount\":").Append(deadlineAttemptRejectedCount);
            sb.Append(",\"commitDeadlineMarginAllStats\":"); LocalLiteL1Json.AppendPercentiles(sb, LocalLiteL1Runtime.ComputePercentiles(commitMarginAll));
            sb.Append(",\"acceptDeadlineMarginAllStats\":"); LocalLiteL1Json.AppendPercentiles(sb, LocalLiteL1Runtime.ComputePercentiles(acceptMarginAllAccepted));
            sb.Append(",\"commitDeadlineMarginModelAcceptedStats\":"); LocalLiteL1Json.AppendPercentiles(sb, LocalLiteL1Runtime.ComputePercentiles(commitMarginModelAccepted));
            sb.Append(",\"acceptDeadlineMarginModelAcceptedStats\":"); LocalLiteL1Json.AppendPercentiles(sb, LocalLiteL1Runtime.ComputePercentiles(acceptMarginModelAccepted));
            sb.Append(",\"attemptDeadlineMarginRejectedStats\":"); LocalLiteL1Json.AppendPercentiles(sb, LocalLiteL1Runtime.ComputePercentiles(attemptMarginRejected));
            sb.Append('}');
            sb.Append(",\"frameMsStats\":"); LocalLiteL1Json.AppendPercentiles(sb, LocalLiteL1Runtime.ComputePercentiles(frameMsList));
            sb.Append(",\"gcGen0Delta\":").Append(gcGen0Delta);
            sb.Append(",\"gcGen1Delta\":").Append(gcGen1Delta);
            sb.Append(",\"gcGen2Delta\":").Append(gcGen2Delta);
            sb.Append(",\"managedMemoryDeltaBytes\":").Append(memDeltaBytes);
            sb.Append('}');
            sb.Append(",\"rounds\":[");
            for (int i = 0; i < rounds.Count; i++)
            {
                if (i > 0) sb.Append(',');
                L1VerifyRoundRecord rr = rounds[i];
                sb.Append("{\"roundIndex\":").Append(rr.RoundIndex);
                sb.Append(",\"roomId\":"); LocalLiteL1Json.AppendQuoted(sb, rr.RoomId);
                sb.Append(",\"roundId\":"); LocalLiteL1Json.AppendQuoted(sb, rr.RoundId);
                sb.Append(",\"scopeId\":"); LocalLiteL1Json.AppendQuoted(sb, rr.ScopeId);
                sb.Append(",\"openingFactsDigest\":"); LocalLiteL1Json.AppendQuoted(sb, rr.OpeningFactsDigest);
                sb.Append(",\"sessionGeneration\":").Append(rr.SessionGeneration);
                sb.Append(",\"roomOpenToReadyMs\":"); LocalLiteL1Json.AppendDouble(sb, rr.RoomOpenToReadyMs);
                sb.Append(",\"humanActionsSubmitted\":").Append(rr.HumanActionsSubmitted);
                sb.Append(",\"humanActionsAccepted\":").Append(rr.HumanActionsAccepted);
                sb.Append(",\"humanActionsRejected\":").Append(rr.HumanActionsRejected);
                sb.Append(",\"roomClosedCleanly\":"); LocalLiteL1Json.AppendBool(sb, rr.RoomClosedCleanly);
                sb.Append(",\"sessionDisposed\":"); LocalLiteL1Json.AppendBool(sb, rr.SessionDisposed);
                sb.Append(",\"conservation\":"); LocalLiteL1Json.AppendConservation(sb, rr.Conservation);
                sb.Append(",\"diagnostics\":"); LocalLiteL1Json.AppendRoomDiagnostics(sb, rr.Diagnostics);
                sb.Append('}');
            }
            sb.Append("]}");
            return sb.ToString();
        }

        private static string ComputeOpeningFactsDigest(PlayerTableViewState view)
        {
            var sb = new StringBuilder();
            sb.Append(view.Board.DealerSeat.ToString(CultureInfo.InvariantCulture));
            sb.Append('|');
            for (int i = 0; i < view.Board.DoraIndicators.Count; i++)
            {
                if (i > 0) sb.Append(',');
                sb.Append(view.Board.DoraIndicators[i].ToString(CultureInfo.InvariantCulture));
            }
            sb.Append('|');
            if (view.Own != null)
            {
                for (int i = 0; i < view.Own.ClosedTiles.Count; i++)
                {
                    if (i > 0) sb.Append(',');
                    sb.Append(view.Own.ClosedTiles[i].ToString(CultureInfo.InvariantCulture));
                }
            }

            using var sha = SHA256.Create();
            byte[] hash = sha.ComputeHash(Encoding.UTF8.GetBytes(sb.ToString()));
            var hex = new StringBuilder(hash.Length * 2);
            for (int i = 0; i < hash.Length; i++) hex.Append(hash[i].ToString("x2", CultureInfo.InvariantCulture));
            return hex.ToString();
        }

        private static bool IsValidOpaqueIdentity(string roomId, string roundId, string scopeId)
        {
            const string prefix = "local-lite-";
            if (string.IsNullOrEmpty(roomId) ||
                !roomId.StartsWith(prefix, StringComparison.Ordinal) ||
                roomId.Length != prefix.Length + 32 ||
                !IsLowerHex(roomId, prefix.Length, 32))
            {
                return false;
            }

            if (string.IsNullOrEmpty(roundId) ||
                !roundId.StartsWith(roomId + "-r", StringComparison.Ordinal))
            {
                return false;
            }

            if (string.IsNullOrEmpty(scopeId) ||
                scopeId.IndexOf("seeded-", StringComparison.OrdinalIgnoreCase) >= 0 ||
                scopeId.Length != 32 ||
                !IsLowerHex(scopeId, 0, 32))
            {
                return false;
            }

            return true;
        }

        private static bool IsLowerHex(string value, int start, int length)
        {
            for (int i = 0; i < length; i++)
            {
                char c = value[start + i];
                if (!((c >= '0' && c <= '9') || (c >= 'a' && c <= 'f')))
                {
                    return false;
                }
            }
            return true;
        }

        private static string ComputeFileSha256(string path)
        {
            using var sha = SHA256.Create();
            using FileStream fs = File.OpenRead(path);
            byte[] hash = sha.ComputeHash(fs);
            var sb = new StringBuilder(hash.Length * 2);
            for (int i = 0; i < hash.Length; i++) sb.Append(hash[i].ToString("x2", CultureInfo.InvariantCulture));
            return sb.ToString();
        }

        private IEnumerator WaitForScene(SceneId scene, float timeoutSeconds)
        {
            float timer = 0f;
            while (AppRoot.Instance?.Router?.CurrentScene != scene && timer < timeoutSeconds)
            {
                timer += Time.unscaledDeltaTime;
                yield return null;
            }
        }

        private static void FailLocalSmoke(string message, int exitCode)
        {
            Debug.LogError("SMOKE_ERROR: " + message);
            Application.Quit(exitCode);
        }

        private void OnGUI()
        {
            if (!_startupBlocked) return;
            const float panelWidth = 520f;
            const float panelHeight = 150f;
            var panel = new Rect((Screen.width - panelWidth) * 0.5f, (Screen.height - panelHeight) * 0.5f, panelWidth, panelHeight);
            GUI.Box(panel, "G2 Local Lite");
            GUI.Label(new Rect(panel.x + 20f, panel.y + 35f, panel.width - 40f, 50f),
                "Test data storage is unavailable. No game was started. Check the folder permissions and restart.\nLOCAL_LITE_STARTUP_STORAGE_UNAVAILABLE");
            if (GUI.Button(new Rect(panel.x + 180f, panel.y + 95f, 160f, 36f), "退出 / Exit"))
                Application.Quit();
        }
    }
}
