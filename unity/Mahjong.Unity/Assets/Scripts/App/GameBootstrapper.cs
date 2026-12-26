#nullable enable
using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using UnityEngine;
using UnityEngine.EventSystems;
using UnityEngine.UI;
using Mahjong.Client;
using Mahjong.Contracts;
using Mahjong.Unity.Spectator;
using Wire = Mahjong.Contracts.Wire;
using Mahjong.Unity.Table;
using Mahjong.Unity.UI;
using Mahjong.Unity.UI.Prototype;
using Mahjong.Unity.UI.Session;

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
                // Keep the run identity unique while leaving enough room for the
                // match/round save's atomic temporary suffix on Windows.
                string liteRunId = DateTime.UtcNow.ToString("yyyyMMddTHHmmssfffZ") + "-" +
                    Guid.NewGuid().ToString("N").Substring(0, 16);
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
                    if (args[i] == "-club-check" || args[i] == "-smoke-test" || args[i] == "-smoke-localhost" || args[i] == "-g2-local-lite-lifecycle" || args[i] == "-g2-local-lite-ai-smoke" || args[i] == "-g2-local-lite-v3-round-smoke" || args[i] == "-g2-local-lite-v3-phase3-smoke" || args[i] == "-g2-local-lite-v3-phase4-smoke" || args[i] == "-g2-local-lite-v3-phase5-smoke")
                {
                    Application.runInBackground = true;
                    _smokeInputOverride = true;
                    Debug.Log("SMOKE_INPUT_OVERRIDE: focus/pause gates cleared per synthetic smoke click; pointer and Button.onClick remain real.");
                    break;
                }
            }

            AppRoot.EnsureInitialized(_config, _theme,
                string.IsNullOrWhiteSpace(persistentDataPath) ? _config.localLiteDataRoot : persistentDataPath);
            LocalLiteFrameDiagnostics.ConfigureFromCli(
                args,
                _config.localLiteMode && LocalLiteRunContext.Enabled,
                Application.platform,
                LocalLiteRunContext.RunRoot);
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
#if G2_LOCAL_LITE && UNITY_STANDALONE_WIN && !UNITY_EDITOR
                    if (args[i] == "-club-check" && i+2 < args.Length)
                    {
                        StartCoroutine(RunClubSmoke(args[i+1], args[i+2]));
                        break;
                    }
                    if (args[i] == "-g2-local-lite-ai-smoke")
                    {
                        StartCoroutine(RunLocalLiteModelSmokeSequence());
                        break;
                    }
                    if (args[i] == "-g2-local-lite-v3-round-smoke" && i + 1 < args.Length)
                    {
                        string dir = args[i + 1];
                        StartCoroutine(RunLocalLiteV3RoundSmokeSequence(dir));
                        break;
                    }
                    if (args[i] == "-g2-local-lite-v3-phase3-smoke" && i + 1 < args.Length)
                    {
                        string dir = args[i + 1];
                        StartCoroutine(RunLocalLiteV3Phase3SmokeSequence(dir));
                        break;
                    }
                    if (args[i] == "-g2-local-lite-v3-phase5-smoke" && i + 1 < args.Length)
                    {
                        StartCoroutine(RunLocalLiteV3Phase3SmokeSequence(args[i + 1], true));
                        break;
                    }
                    if (args[i] == "-g2-local-lite-v3-phase4-smoke" && i + 1 < args.Length)
                    {
                        string dir = args[i + 1];
                        string? negMode = null;
                        for (int j = 0; j + 1 < args.Length; j++)
                        {
                            if (args[j] == "-v3-phase4-neg")
                            {
                                negMode = args[j + 1];
                                break;
                            }
                        }
                        StartCoroutine(RunLocalLiteV3Phase4SmokeSequence(dir, negMode));
                        break;
                    }
#endif
                }
            }
        }

#if G2_LOCAL_LITE && UNITY_STANDALONE_WIN && !UNITY_EDITOR
        private IEnumerator RunLocalLiteModelSmokeSequence()
        {
            AppRoot? app = AppRoot.Instance;
            if (app == null || !(app.Composition.ChannelFactory is LocalTableChannelFactory))
            {
                Debug.LogError("LOCAL_AI1300_PLAYER_PROBE_FAILED context");
                Application.Quit(1);
                yield break;
            }
            Task<LocalGameStartResult> start = app.Router.StartLocalGameAsync(null);
            float deadline = Time.realtimeSinceStartup + 90f;
            while (!start.IsCompleted && Time.realtimeSinceStartup < deadline) yield return null;
            if (!start.IsCompleted || start.IsFaulted || start.IsCanceled || start.Result.Status != LocalGameStartStatus.Started)
            {
                Debug.LogError("LOCAL_AI1300_PLAYER_PROBE_FAILED start");
                Application.Quit(1);
                yield break;
            }
            var mapper = new PlayerTableProjectionMapper(new SystemTableClientClock());
            var intents = new TableCommandIntentFactory(new SystemTableClientClock());
            string lastDecision = string.Empty;
            string failure = string.Empty;
            while (Time.realtimeSinceStartup < deadline &&
                   (LocalTableChannelFactory.ModelAppliedForSeat(1) == 0 ||
                    LocalTableChannelFactory.ModelAppliedForSeat(2) == 0 ||
                    LocalTableChannelFactory.ModelAppliedForSeat(3) == 0))
            {
                SessionCoordinator? coordinator = app.Composition.SessionCoordinator;
                if (coordinator?.Current.PlayerSnapshot == null || coordinator.Current.Binding == null)
                {
                    yield return null;
                    continue;
                }
                PlayerTableViewState view = mapper.Project(coordinator.Current);
                PlayerDecisionState? decision = view.Own?.Decision;
                if (decision == null || decision.DecisionId == lastDecision)
                {
                    yield return null;
                    continue;
                }
                PlayerLegalActionState? action = null;
                foreach (PlayerActionKind preferred in new[] { PlayerActionKind.DrawTile, PlayerActionKind.DiscardTile, PlayerActionKind.Pass })
                {
                    for (int i = 0; i < decision.Candidates.Count; i++)
                        if (decision.Candidates[i].Action == preferred) { action = decision.Candidates[i]; break; }
                    if (action != null) break;
                }
                if (action == null) { failure = "no_supported_human_action"; break; }
                TableCommandIntent? intent = null;
                try
                {
                    var owner = new TableCommandOwnerContext(new RequestId("ai1300-smoke-" + Guid.NewGuid().ToString("N")),
                        new RequestScopeId(view.Identity.ScopeId), new StateVersion(view.Identity.StateVersion), new OwnerEpoch(view.Identity.OwnerEpoch));
                    intent = intents.CreateSubmitAction(view, action, owner);
                }
                catch (Exception) { failure = "human_intent"; }
                if (intent == null) break;
                lastDecision = decision.DecisionId;
                Task<CommandSubmission> submit = coordinator.SubmitAsync(intent.Command, CancellationToken.None);
                while (!submit.IsCompleted && Time.realtimeSinceStartup < deadline) yield return null;
                if (!submit.IsCompleted || submit.IsFaulted || submit.IsCanceled || !submit.Result.Sent)
                { failure = "human_submit"; break; }
                yield return null;
            }
            bool passed = failure.Length == 0;
            for (int seat = 1; seat < 4; seat++)
            {
                long calls = LocalTableChannelFactory.ModelCallsForSeat(seat);
                long applied = LocalTableChannelFactory.ModelAppliedForSeat(seat);
                long fallbacks = LocalTableChannelFactory.ModelFallbacksForSeat(seat);
                Debug.Log("LOCAL_AI1300_PLAYER_PROBE seat=" + seat + " calls=" + calls + " applied=" + applied + " fallbacks=" + fallbacks +
                    " forced_selected=" + LocalTableChannelFactory.ForcedSelectedForSeat(seat) +
                    " forced_applied=" + LocalTableChannelFactory.ForcedAppliedForSeat(seat) +
                    " fallback_applied=" + LocalTableChannelFactory.FallbackAppliedForSeat(seat));
                if (calls == 0 || applied == 0) passed = false;
            }
            if (!passed) Debug.LogError("LOCAL_AI1300_PLAYER_PROBE_FAILED " + (failure.Length == 0 ? "missing_seat_evidence" : failure));
            Task<ShutdownResult> shutdown = app.Composition.ShutdownAsync("AI_SMOKE_DONE");
            float shutdownDeadline = Time.realtimeSinceStartup + 10f;
            while (!shutdown.IsCompleted && Time.realtimeSinceStartup < shutdownDeadline) yield return null;
            if (!shutdown.IsCompleted || shutdown.IsFaulted) passed = false;
            if (passed) Debug.Log("LOCAL_AI1300_PLAYER_PROBE_PASS");
            Application.Quit(passed ? 0 : 1);
        }

        [Serializable]
        private sealed class V3Phase3SmokeResult
        {
            public string status = "FAIL";
            public string failure = string.Empty;
            public int roundsCompleted;
            public string[] roundIds = Array.Empty<string>();
            public string[] settlementRoundIds = Array.Empty<string>();
            public int doraSlotCount;
            public bool hasSweepMaterial;
            public bool settlementReentryBlocked;
            public bool nextRoundStateCleared;
            public bool returnedToMenu;
            public int totalReconciledActions;
            public int totalDiscards;
            public int totalPasses;
            public int totalSpecialOrWins;
            public int[] perRoundReconciled = Array.Empty<int>();
            public string[] settlementSummaries = Array.Empty<string>();
            public string[] confirmedActions = Array.Empty<string>();
            public string[] screenshots = Array.Empty<string>();
            public bool phase5WallOpened, phase5PageTurned, phase5Armed, phase5Offer, phase5Selected, phase5Applied;
            public bool phase5FontCoverage, phase5NoOverlap;
        }

        private IEnumerator RunLocalLiteV3Phase3SmokeSequence(string evidenceDir, bool phase5 = false)
        {
            Directory.CreateDirectory(evidenceDir);
            var result = new V3Phase3SmokeResult();
            var shots = new List<string>();
            var roundIds = new List<string>();
            var settlementRoundIds = new List<string>();
            var perRoundReconciled = new List<int>();
            var settlementSummaries = new List<string>();
            var actions = new List<string>();
            var smokeProjectionMapper = new PlayerTableProjectionMapper(new SystemTableClientClock());
            var reconciler = new V3RoundActionReconciler();
            AppRoot? app = AppRoot.Instance;
            LocalTableChannelFactory? factory = app?.Composition.ChannelFactory as LocalTableChannelFactory;
            string failure = app == null || factory == null || !app.Composition.Config.localLiteMode
                ? "LITE_V3_PHASE3_CONTEXT_UNAVAILABLE"
                : string.Empty;

            if (failure.Length == 0)
            {
                float menuDeadline = Time.realtimeSinceStartup + 20f;
                while (app!.Router.CurrentScene != SceneId.Menu && Time.realtimeSinceStartup < menuDeadline)
                    yield return null;
                yield return null;
                Canvas.ForceUpdateCanvases();

                // Prefer Tonpuusen so a full round-by-round match progression completes concisely.
                GameObject? lenBtn = GameObject.Find("LocalLiteMatchLengthButton");
                if (lenBtn != null)
                {
                    string lenLabel = ReadUiLabelText(lenBtn);
                    if (lenLabel.Contains("Hanchan", StringComparison.OrdinalIgnoreCase) ||
                        lenLabel.Contains("半庄", StringComparison.Ordinal))
                    {
                        TryRaycastAndClick(lenBtn, out _);
                        yield return null;
                    }
                }

                GameObject? playBtn = GameObject.Find("PlayButton");
                if (playBtn == null || !TryRaycastAndClick(playBtn, out failure))
                {
                    if (failure.Length == 0) failure = "MENU_PLAY_BUTTON_MISSING";
                }
                else
                {
                var r1ConfirmErr = new string[1];
                yield return WaitAndClickOpeningConfirm(1, r1ConfirmErr);
                if (r1ConfirmErr[0].Length > 0)
                {
                    failure = r1ConfirmErr[0];
                }
                }
            }

            for (int targetRound = 1; targetRound <= 2 && failure.Length == 0; targetRound++)
            {
                TablePresenter? presenter = null;
                V3TableView? v3 = null;
                float tableDeadline = Time.realtimeSinceStartup + 45f;
                while (Time.realtimeSinceStartup < tableDeadline)
                {
                    if (app!.Router.CurrentScene == SceneId.Table)
                    {
                        presenter = UnityEngine.Object.FindFirstObjectByType<TablePresenter>();
                        if (presenter != null && presenter.LatestView?.Own != null && presenter.LatestView.Board.HasData)
                            break;
                    }
                    yield return null;
                }
                yield return null;
                Canvas.ForceUpdateCanvases();
                v3 = presenter?.V3TableView;
                if (presenter == null || !presenter.IsV3TableActive || v3 == null || v3.Graphic == null ||
                    !v3.Graphic.RenderOwnHand || v3.Graphic.mainTexture == Texture2D.whiteTexture ||
                    v3.Graphic.LastDoraSlotCount != 5 || !v3.Graphic.HasSweepMaterial)
                {
                    failure = $"R{targetRound}_V3_INIT_FAILED:slots={v3?.Graphic?.LastDoraSlotCount}:mat={v3?.Graphic?.HasSweepMaterial}";
                    break;
                }

                result.doraSlotCount = v3.Graphic.LastDoraSlotCount;
                result.hasSweepMaterial = v3.Graphic.HasSweepMaterial;

                string thisRoundId = presenter.LatestView!.Identity.RoundId;
                roundIds.Add(thisRoundId);
                if (phase5 && targetRound == 1)
                {
                    var phase5Failure = new string[1];
                    yield return RunPhase5RealBeam(app!, presenter, v3, evidenceDir, result, phase5Failure);
                    if (!string.IsNullOrEmpty(phase5Failure[0])) { failure = phase5Failure[0]; break; }
                }
                if (targetRound == 2)
                {
                    result.nextRoundStateCleared = !string.Equals(roundIds[0], thisRoundId, StringComparison.Ordinal) &&
                                                   !presenter.InteractionState.Selection.HasSelection;
                    if (!result.nextRoundStateCleared)
                    {
                        failure = $"R2_STATE_NOT_CLEAN:r1={roundIds[0]}:r2={thisRoundId}:sel={presenter.InteractionState.Selection.HasSelection}";
                        break;
                    }
                }

                yield return new WaitForEndOfFrame();
                // Capture sweep at rest (t0), early-mid active (t1), and late-mid active (t2) using shader 2.4s cycle.
                float syncDeadline = Time.realtimeSinceStartup + 3.0f;
                while (Time.realtimeSinceStartup < syncDeadline)
                {
                    float mod = Time.time % 2.4f;
                    if (mod >= 1.50f && mod <= 2.15f) break;
                    yield return null;
                }
                yield return new WaitForEndOfFrame();
                string t0Shot = Path.Combine(evidenceDir, $"0{targetRound}-table-sweep-t0.png");
                CaptureFrame(t0Shot);
                shots.Add(t0Shot);

                syncDeadline = Time.realtimeSinceStartup + 3.0f;
                while (Time.realtimeSinceStartup < syncDeadline)
                {
                    float mod = Time.time % 2.4f;
                    if (mod >= 0.34f && mod <= 0.50f) break;
                    yield return null;
                }
                yield return new WaitForEndOfFrame();
                string t1Shot = Path.Combine(evidenceDir, $"0{targetRound}-table-sweep-t1.png");
                CaptureFrame(t1Shot);
                shots.Add(t1Shot);

                syncDeadline = Time.realtimeSinceStartup + 3.0f;
                while (Time.realtimeSinceStartup < syncDeadline)
                {
                    float mod = Time.time % 2.4f;
                    if (mod >= 0.72f && mod <= 0.90f) break;
                    yield return null;
                }
                yield return new WaitForEndOfFrame();
                string t2Shot = Path.Combine(evidenceDir, $"0{targetRound}-table-sweep-t2.png");
                CaptureFrame(t2Shot);
                shots.Add(t2Shot);

                // Play real UI clicks reconciled through V3RoundActionReconciler until Settlement opens.
                SessionCoordinator? coordinator = app!.Composition.SessionCoordinator;
                if (coordinator == null)
                {
                    failure = $"R{targetRound}_SESSION_COORDINATOR_MISSING";
                    break;
                }

                reconciler.Clear();
                void OnPhase3Receipt(object? sender, TableReceiptResolvedEventArgs e)
                {
                    reconciler.RecordReceipt(e);
                }
                void OnPhase3SessionChanged(object? sender, SessionViewState s)
                {
                    PlayerTableViewState? projected = s.PlayerSnapshot != null ? smokeProjectionMapper.Project(s) : null;
                    reconciler.RecordPublication(s, projected);
                }
                void OnPhase3IntentSubmitted(TableCommandIntent intent)
                {
                    reconciler.RecordSubmission(intent);
                }

                coordinator.ReceiptResolved += OnPhase3Receipt;
                coordinator.Changed += OnPhase3SessionChanged;
                presenter.IntentSubmitted += OnPhase3IntentSubmitted;
                if (coordinator.Current != null)
                {
                    OnPhase3SessionChanged(this, coordinator.Current);
                }

                int roundReconciledCount = 0;
                try
                {
                    float roundDeadline = Time.realtimeSinceStartup + 420f;
                    string lastConfirmedDecisionId = string.Empty;
                    bool midCaptured = false;
                    bool actionShotCaptured = false;

                    while (Time.realtimeSinceStartup < roundDeadline &&
                           app!.Router.CurrentScene == SceneId.Table &&
                           failure.Length == 0)
                    {
                        PlayerTableViewState? view = presenter.LatestView;
                        if (view != null && (view.Board.Phase == PlayerGamePhase.RoundEnd || view.Board.Phase == PlayerGamePhase.MatchEnd))
                        {
                            break;
                        }

                        if (!midCaptured && view != null)
                        {
                            int maxRiver = 0;
                            foreach (var s in view.Seats)
                                if (s.Discards.Count > maxRiver) maxRiver = s.Discards.Count;
                            if (maxRiver >= 5)
                            {
                                yield return new WaitForEndOfFrame();
                                string midShot = Path.Combine(evidenceDir, $"0{targetRound}-midround.png");
                                CaptureFrame(midShot);
                                shots.Add(midShot);
                                midCaptured = true;
                            }
                        }

                        PlayerDecisionState? dec = view?.Own?.Decision;
                        if (dec == null ||
                            string.Equals(dec.DecisionId, lastConfirmedDecisionId, StringComparison.Ordinal) ||
                            presenter.InteractionState.Pending != null)
                        {
                            yield return null;
                            continue;
                        }

                        if (view!.Own!.Control != null && view.Own.Control.ControlledByComputer)
                        {
                            failure = $"R{targetRound}_CONTROL_HANDED_TO_COMPUTER:dec={dec.DecisionId}";
                            break;
                        }

                        yield return null;
                        Canvas.ForceUpdateCanvases();
                        view = presenter.LatestView;
                        dec = view?.Own?.Decision;
                        if (dec == null ||
                            string.Equals(dec.DecisionId, lastConfirmedDecisionId, StringComparison.Ordinal) ||
                            presenter.InteractionState.Pending != null)
                        {
                            continue;
                        }

                        bool hasDraw = false;
                        string? tsumoOptionId = null;
                        string? ronOptionId = null;
                        string? passOptionId = null;
                        var discardOptions = new Dictionary<uint, string>();
                        for (int i = 0; i < dec.Candidates.Count; i++)
                        {
                            var cand = dec.Candidates[i];
                            if (cand.Action == PlayerActionKind.DrawTile) hasDraw = true;
                            else if (cand.Action == PlayerActionKind.DeclareTsumo) tsumoOptionId = cand.OptionId;
                            else if (cand.Action == PlayerActionKind.DeclareRon) ronOptionId = cand.OptionId;
                            else if (cand.Action == PlayerActionKind.Pass) passOptionId = cand.OptionId;
                            else if (cand.Action == PlayerActionKind.DiscardTile && cand.TileIds.Count > 0 && !discardOptions.ContainsKey(cand.TileIds[0]))
                                discardOptions[cand.TileIds[0]] = cand.OptionId;
                        }

                        GameObject? tsumoGo = GameObject.Find("TsumoButton");
                        GameObject? ronGo = GameObject.Find("RonButton");
                        GameObject? discardBtnGo = GameObject.Find("DiscardButton");
                        GameObject? passGo = GameObject.Find("PassButton");

                        if (tsumoOptionId != null && tsumoGo != null && tsumoGo.activeInHierarchy && tsumoGo.GetComponent<Button>()?.interactable == true)
                        {
                            var step = new V3SmokeStepOutcome();
                            yield return ExecuteReconciledSmokeClick(
                                presenter, reconciler, view, tsumoGo, false,
                                PlayerActionKind.DeclareTsumo, tsumoOptionId, dec.ControlEpoch, null, null,
                                $"R{targetRound}_TSUMO_NOT_RECONCILED", step);
                            if (step.RevokedWithoutSubmission) { yield return null; continue; }
                            if (step.Failure.Length > 0) { failure = step.Failure; break; }
                            roundReconciledCount++;
                            result.totalReconciledActions++;
                            result.totalSpecialOrWins++;
                            lastConfirmedDecisionId = dec.DecisionId;
                            actions.Add($"R{targetRound}:TSUMO:dec={dec.DecisionId}:opt={tsumoOptionId}:epoch={dec.ControlEpoch}:req={step.Attempt!.ExpectedRequestId}:cmdVer={step.Evidence!.CommandVersion}:eventSeq={step.Evidence.EventSeq}:{step.Evidence.PublicProof}");
                            yield return null;
                            continue;
                        }

                        if (ronOptionId != null && ronGo != null && ronGo.activeInHierarchy && ronGo.GetComponent<Button>()?.interactable == true)
                        {
                            var step = new V3SmokeStepOutcome();
                            yield return ExecuteReconciledSmokeClick(
                                presenter, reconciler, view, ronGo, false,
                                PlayerActionKind.DeclareRon, ronOptionId, dec.ControlEpoch, null, null,
                                $"R{targetRound}_RON_NOT_RECONCILED", step);
                            if (step.RevokedWithoutSubmission) { yield return null; continue; }
                            if (step.Failure.Length > 0) { failure = step.Failure; break; }
                            roundReconciledCount++;
                            result.totalReconciledActions++;
                            result.totalSpecialOrWins++;
                            lastConfirmedDecisionId = dec.DecisionId;
                            actions.Add($"R{targetRound}:RON:dec={dec.DecisionId}:opt={ronOptionId}:epoch={dec.ControlEpoch}:req={step.Attempt!.ExpectedRequestId}:cmdVer={step.Evidence!.CommandVersion}:eventSeq={step.Evidence.EventSeq}:{step.Evidence.PublicProof}");
                            yield return null;
                            continue;
                        }

                        if (hasDraw && discardBtnGo != null && discardBtnGo.activeInHierarchy && discardBtnGo.GetComponent<Button>()?.interactable == true)
                        {
                            var step = new V3SmokeStepOutcome();
                            yield return ExecuteReconciledSmokeClick(
                                presenter, reconciler, view, discardBtnGo, false,
                                PlayerActionKind.DrawTile, null, dec.ControlEpoch, null, null,
                                $"R{targetRound}_DRAW_NOT_RECONCILED", step);
                            if (step.RevokedWithoutSubmission) { yield return null; continue; }
                            if (step.Failure.Length > 0) { failure = step.Failure; break; }
                            roundReconciledCount++;
                            result.totalReconciledActions++;
                            lastConfirmedDecisionId = dec.DecisionId;
                            actions.Add($"R{targetRound}:DRAW:dec={dec.DecisionId}:epoch={dec.ControlEpoch}:req={step.Attempt!.ExpectedRequestId}:cmdVer={step.Evidence!.CommandVersion}:eventSeq={step.Evidence.EventSeq}:{step.Evidence.PublicProof}");
                            yield return null;
                            continue;
                        }

                        if (discardOptions.Count > 0)
                        {
                            int ownSeatIdx = PlayerTableV3Mapper.ResolveOwnSeat(view);
                            int totalDiscardsBefore = 0;
                            for (int si = 0; si < view.Seats.Count; si++)
                                totalDiscardsBefore += view.Seats[si].Discards.Count + view.Seats[si].Melds.Count;
                            bool isDealerOpening14 = totalDiscardsBefore == 0;
                            int slot = -1;
                            uint expectedTile = 0;
                            bool expectedTsumogiri = false;
                            if (!isDealerOpening14 &&
                                view.Own.DrawnTileId.HasValue &&
                                discardOptions.ContainsKey(view.Own.DrawnTileId.Value))
                            {
                                slot = view.Own.ClosedTiles.Count;
                                expectedTile = view.Own.DrawnTileId.Value;
                                expectedTsumogiri = true;
                            }
                            else
                            {
                                var closedField = typeof(TablePresenter).GetField("_displayedClosedTiles",
                                    System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic);
                                var displayed = closedField?.GetValue(presenter) as List<uint>;
                                if (displayed != null)
                                {
                                    for (int sIdx = 0; sIdx < displayed.Count && sIdx < 13; sIdx++)
                                    {
                                        if (discardOptions.ContainsKey(displayed[sIdx]) &&
                                            v3.GetOwnSlotObject(sIdx) is { activeInHierarchy: true })
                                        {
                                            slot = sIdx;
                                            expectedTile = displayed[sIdx];
                                            expectedTsumogiri = false;
                                            break;
                                        }
                                    }
                                }
                                if (slot < 0 && view.Own.DrawnTileId.HasValue && discardOptions.ContainsKey(view.Own.DrawnTileId.Value))
                                {
                                    slot = view.Own.ClosedTiles.Count;
                                    expectedTile = view.Own.DrawnTileId.Value;
                                    expectedTsumogiri = !isDealerOpening14;
                                }
                            }

                            GameObject? slotGo = slot >= 0 ? v3.GetOwnSlotObject(slot) : null;
                            if (slotGo == null)
                            {
                                failure = $"R{targetRound}_DISCARD_SLOT_MISSING";
                                break;
                            }
                            string dOpt = discardOptions.TryGetValue(expectedTile, out var matchedOpt) ? matchedOpt : string.Empty;
                            var step = new V3SmokeStepOutcome();
                            yield return ExecuteReconciledSmokeClick(
                                presenter, reconciler, view, slotGo, true,
                                PlayerActionKind.DiscardTile, dOpt, dec.ControlEpoch, expectedTile, expectedTsumogiri,
                                $"R{targetRound}_DISCARD_NOT_RECONCILED", step);
                            if (step.RevokedWithoutSubmission) { yield return null; continue; }
                            if (step.Failure.Length > 0) { failure = step.Failure; break; }
                            roundReconciledCount++;
                            result.totalReconciledActions++;
                            result.totalDiscards++;
                            lastConfirmedDecisionId = dec.DecisionId;
                            actions.Add($"R{targetRound}:DISCARD:slot={slot}:tile={expectedTile}:tsumogiri={expectedTsumogiri}:dec={dec.DecisionId}:opt={dOpt}:epoch={dec.ControlEpoch}:req={step.Attempt!.ExpectedRequestId}:cmdVer={step.Evidence!.CommandVersion}:eventSeq={step.Evidence.EventSeq}:{step.Evidence.PublicProof}");
                            yield return null;
                            continue;
                        }

                        if (passOptionId != null && passGo != null && passGo.activeInHierarchy && passGo.GetComponent<Button>()?.interactable == true)
                        {
                            if (!actionShotCaptured)
                            {
                                yield return new WaitForEndOfFrame();
                                string actShot = Path.Combine(evidenceDir, $"0{targetRound}-action-options.png");
                                CaptureFrame(actShot);
                                shots.Add(actShot);
                                actionShotCaptured = true;
                            }
                            PlayerTableViewState? postShotView = presenter.LatestView;
                            if (postShotView == null ||
                                postShotView.Board.Phase == PlayerGamePhase.RoundEnd ||
                                postShotView.Board.Phase == PlayerGamePhase.MatchEnd ||
                                postShotView.Own?.Decision == null ||
                                !string.Equals(postShotView.Own.Decision.DecisionId, dec.DecisionId, StringComparison.Ordinal))
                            {
                                yield return null;
                                continue;
                            }
                            var step = new V3SmokeStepOutcome();
                            yield return ExecuteReconciledSmokeClick(
                                presenter, reconciler, view, passGo, false,
                                PlayerActionKind.Pass, passOptionId, dec.ControlEpoch, null, null,
                                $"R{targetRound}_PASS_NOT_RECONCILED", step);
                            if (step.RevokedWithoutSubmission || step.StaleVersionRetry) { yield return null; continue; }
                            if (step.Failure.Length > 0) { failure = step.Failure; break; }
                            roundReconciledCount++;
                            result.totalReconciledActions++;
                            result.totalPasses++;
                            lastConfirmedDecisionId = dec.DecisionId;
                            actions.Add($"R{targetRound}:PASS:dec={dec.DecisionId}:opt={passOptionId}:epoch={dec.ControlEpoch}:req={step.Attempt!.ExpectedRequestId}:cmdVer={step.Evidence!.CommandVersion}:eventSeq={step.Evidence.EventSeq}:{step.Evidence.PublicProof}");
                            yield return null;
                            continue;
                        }

                        yield return null;
                    }
                }
                finally
                {
                    presenter.IntentSubmitted -= OnPhase3IntentSubmitted;
                    coordinator.ReceiptResolved -= OnPhase3Receipt;
                    coordinator.Changed -= OnPhase3SessionChanged;
                }

                perRoundReconciled.Add(roundReconciledCount);
                if (failure.Length == 0 && roundReconciledCount < 1)
                {
                    failure = $"R{targetRound}_ZERO_RECONCILED_ACTIONS";
                }
                if (failure.Length > 0)
                {
                    break;
                }

                float settleWait = Time.realtimeSinceStartup + 25f;
                while (Time.realtimeSinceStartup < settleWait && app!.Router.CurrentScene != SceneId.Settlement)
                    yield return null;
                if (app!.Router.CurrentScene != SceneId.Settlement)
                {
                    failure = $"R{targetRound}_SETTLEMENT_NOT_OPENED:scene={app.Router.CurrentScene}";
                    break;
                }

                SettlementPresenter? settle = null;
                float settleReady = Time.realtimeSinceStartup + 15f;
                while (Time.realtimeSinceStartup < settleReady)
                {
                    settle = UnityEngine.Object.FindFirstObjectByType<SettlementPresenter>();
                    if (settle != null && !string.IsNullOrEmpty(settle.CurrentRoundInfoSummary)) break;
                    yield return null;
                }
                if (settle == null)
                {
                    failure = $"R{targetRound}_SETTLEMENT_PRESENTER_MISSING";
                    break;
                }

                SettlementViewModel model = SettlementModelExtractor.Extract(app.Composition.SessionView?.Current);
                string settledId = model.Round?.RoundId ?? string.Empty;
                settlementRoundIds.Add(settledId);
                if (!string.Equals(settledId, thisRoundId, StringComparison.Ordinal))
                {
                    failure = $"R{targetRound}_SETTLEMENT_ROUND_MISMATCH:table={thisRoundId}:settle={settledId}";
                    break;
                }

                string? paySummary = settle.CurrentPaymentsSummary;
                string? scoresSummary = settle.CurrentNewScoresSummary;
                settlementSummaries.Add(
                    $"r={settledId}|pay={paySummary?.Replace('\n', ' ')}|scores={scoresSummary}");
                if (string.IsNullOrEmpty(paySummary) ||
                    paySummary!.Contains("尚未到达", StringComparison.Ordinal) ||
                    string.IsNullOrEmpty(scoresSummary) ||
                    !scoresSummary!.Contains("席位0:", StringComparison.Ordinal))
                {
                    failure = $"R{targetRound}_SETTLEMENT_SCORES_MISSING:pay={paySummary}:new={scoresSummary}";
                    break;
                }

                if (targetRound == 1)
                {
                    result.settlementReentryBlocked = !app.Router.TryOpenLocalMatchSettlement(thisRoundId);
                    if (!result.settlementReentryBlocked)
                    {
                        failure = "SETTLEMENT_REENTRY_NOT_BLOCKED";
                        break;
                    }
                }

                result.roundsCompleted = targetRound;
                yield return new WaitForEndOfFrame();
                string settleShot = Path.Combine(evidenceDir, $"0{targetRound}-settlement.png");
                CaptureFrame(settleShot);
                shots.Add(settleShot);

                if (targetRound == 1)
                {
                    GameObject? contGo = GameObject.Find("LocalLiteRestartButton");
                    if (contGo == null || !contGo.activeInHierarchy || !TryRaycastAndClick(contGo, out failure))
                    {
                        if (failure.Length == 0) failure = "R1_CONTINUE_BUTTON_FAILED";
                        break;
                    }
                    float dlgDeadline = Time.realtimeSinceStartup + 10f;
                    GameObject? confirmBtn = null;
                    while (Time.realtimeSinceStartup < dlgDeadline)
                    {
                        confirmBtn = GameObject.Find("OpeningChoiceConfirm");
                        if (confirmBtn != null && confirmBtn.activeInHierarchy) break;
                        yield return null;
                    }
                    yield return null;
                    yield return new WaitForEndOfFrame();
                    Canvas.ForceUpdateCanvases();
                    if (confirmBtn == null || !TryRaycastAndClick(confirmBtn, out failure))
                    {
                        if (failure.Length == 0) failure = "R2_OPENING_CONFIRM_MISSING";
                        break;
                    }
                }
                else
                {
                    GameObject? backGo = GameObject.Find("BackButton");
                    if (backGo == null || !backGo.activeInHierarchy || !TryRaycastAndClick(backGo, out failure))
                    {
                        if (failure.Length == 0) failure = "R2_BACK_TO_MENU_FAILED";
                        break;
                    }
                    float menuWait = Time.realtimeSinceStartup + 20f;
                    while (Time.realtimeSinceStartup < menuWait && app.Router.CurrentScene != SceneId.Menu)
                        yield return null;
                    result.returnedToMenu = app.Router.CurrentScene == SceneId.Menu;
                    if (!result.returnedToMenu)
                    {
                        failure = "DID_NOT_RETURN_TO_MENU";
                        break;
                    }
                    yield return new WaitForEndOfFrame();
                    string menuShot = Path.Combine(evidenceDir, "03-returned-to-menu.png");
                    CaptureFrame(menuShot);
                    shots.Add(menuShot);
                }
            }

            if (failure.Length == 0 && (result.roundsCompleted < 2 || result.totalReconciledActions < 2 || !result.settlementReentryBlocked || !result.nextRoundStateCleared || !result.returnedToMenu))
            {
                failure = $"INCOMPLETE_PHASE3_SMOKE:rounds={result.roundsCompleted}:reconciled={result.totalReconciledActions}:reentry={result.settlementReentryBlocked}:cleared={result.nextRoundStateCleared}:menu={result.returnedToMenu}";
            }

            result.status = failure.Length == 0 ? "PASS" : "FAIL";
            result.failure = failure;
            result.roundIds = roundIds.ToArray();
            result.settlementRoundIds = settlementRoundIds.ToArray();
            result.perRoundReconciled = perRoundReconciled.ToArray();
            result.settlementSummaries = settlementSummaries.ToArray();
            result.confirmedActions = actions.ToArray();
            result.screenshots = shots.ToArray();
            try
            {
                File.WriteAllText(Path.Combine(evidenceDir, "v3-phase3-smoke-result.json"),
                    JsonUtility.ToJson(result, true) + "\n");
            }
            catch { }

            if (app != null)
            {
                Task<ShutdownResult> shutdown = app.Composition.ShutdownAsync("V3_PHASE3_SMOKE_DONE");
                float sdDeadline = Time.realtimeSinceStartup + 10f;
                while (!shutdown.IsCompleted && Time.realtimeSinceStartup < sdDeadline) yield return null;
            }
            if (result.status == "PASS")
                Debug.Log($"LOCAL_LITE_V3_PHASE3_SMOKE_PASS rounds={result.roundsCompleted} discards={result.totalDiscards} passes={result.totalPasses} wins={result.totalSpecialOrWins}");
            else
                Debug.LogError("LOCAL_LITE_V3_PHASE3_SMOKE_FAILED: " + failure);
            Application.Quit(result.status == "PASS" ? 0 : 1);
        }

        private IEnumerator RunPhase5RealBeam(AppRoot app, TablePresenter presenter, V3TableView v3,
            string evidenceDir, V3Phase3SmokeResult result, string[] failure)
        {
            var entry = v3.transform.Find("V3WallToggle")?.gameObject;
            if (entry == null || !TryRaycastAndClick(entry, out failure[0])) yield break;
            result.phase5WallOpened = v3.IsWallOpen;
            yield return null;
            result.phase5NoOverlap = presenter.WallStatusOverlaysSuppressed;
            var required = Resources.Load<TextAsset>("V3/phase5-wall-font-characters");
            string glyphs = required != null ? required.text.Replace("\n", "").Replace("\r", "") : string.Empty;
            for (uint i = 0; i < 136; i++) glyphs += TileTextHelper.FormatTile(i);
            foreach (var kind in new[] { PlayerBeamSwapSlotKind.Wall, PlayerBeamSwapSlotKind.DeadWall, PlayerBeamSwapSlotKind.Replacement })
                glyphs += TileTextHelper.FormatBeamSwapSlotKind(kind, 135);
            result.phase5FontCoverage = required != null && v3.HasWallFontCharacters(glyphs);
            if (!result.phase5NoOverlap || !result.phase5FontCoverage) { failure[0] = "PHASE5_FONT_OR_OVERLAY_INVALID"; yield break; }
            yield return new WaitForEndOfFrame();
            CaptureFrame(Path.Combine(evidenceDir, "phase5-wall-ordinary.png"));
            var next = v3.transform.Find("V3WallPanel/WallNext")?.GetComponent<Button>();
            var page = v3.transform.Find("V3WallPanel/WallPage")?.gameObject;
            string previousPage = page != null ? ReadUiLabelText(page) : string.Empty;
            if (next != null && next.interactable && page != null)
                result.phase5PageTurned = TryRaycastAndClick(next.gameObject, out failure[0]) &&
                    !string.Equals(previousPage, ReadUiLabelText(page), StringComparison.Ordinal);
            else { failure[0] = "PHASE5_PAGE_NOT_AVAILABLE"; yield break; }
            if (!result.phase5PageTurned) { if (failure[0].Length == 0) failure[0] = "PHASE5_PAGE_NOT_CHANGED"; yield break; }
            yield return new WaitForEndOfFrame();
            CaptureFrame(Path.Combine(evidenceDir, "phase5-wall-paged.png"));
            if (!TryRaycastAndClick(entry, out failure[0])) yield break;
            var arm = GameObject.Find("BeamSwapButton");
            if (arm == null || !TryRaycastAndClick(arm, out failure[0])) { if (failure[0].Length == 0) failure[0] = "PHASE5_ARM_MISSING"; yield break; }
            float deadline = Time.realtimeSinceStartup + 15f;
            while (Time.realtimeSinceStartup < deadline && (presenter.LatestView?.Own?.Cheat?.ArmedCheatKind != PlayerArmedDrawCheatKind.BeamSwap || presenter.InteractionState.Pending != null)) yield return null;
            result.phase5Armed = presenter.LatestView?.Own?.Cheat?.ArmedCheatKind == PlayerArmedDrawCheatKind.BeamSwap;
            if (!result.phase5Armed) { failure[0] = "PHASE5_ARM_NOT_CONFIRMED"; yield break; }
            var own = presenter.LatestView!.Own!;
            var displayed = new List<uint>();
            PlayerTableV3Mapper.BuildDisplayedClosedTiles(own, presenter.IsHandSortEnabled, displayed);
            int discard = -1;
            for (int i = 0; i < displayed.Count && discard < 0; i++)
                foreach (var c in own.Decision!.Candidates)
                    if (c.Action == PlayerActionKind.DiscardTile && c.TileIds.Count > 0 && c.TileIds[0] == displayed[i]) { discard = i; break; }
            if (discard < 0 && own.DrawnTileId.HasValue) discard = displayed.Count;
            GameObject? hand = discard >= 0 ? v3.GetOwnSlotObject(discard) : null;
            if (hand == null || !TryRaycastAndClick(hand, out failure[0])) { if (failure[0].Length == 0) failure[0] = "PHASE5_DISCARD_MISSING"; yield break; }
            yield return null;
            if (!TryRaycastAndClick(hand, out failure[0])) yield break;
            string acted = string.Empty;
            deadline = Time.realtimeSinceStartup + 60f;
            while (Time.realtimeSinceStartup < deadline && presenter.LatestView?.Own?.Cheat?.BeamSwap == null)
            {
                var view = presenter.LatestView;
                if (view?.Board.Phase == PlayerGamePhase.RoundEnd) { failure[0] = "PHASE5_ROUND_ENDED_BEFORE_OFFER"; yield break; }
                var decision = view?.Own?.Decision;
                if (decision != null && presenter.InteractionState.Pending == null && decision.DecisionId != acted)
                {
                    string? name = null;
                    foreach (var c in decision.Candidates)
                        if (c.Action == PlayerActionKind.DrawTile) { name = "DiscardButton"; break; }
                        else if (c.Action == PlayerActionKind.Pass) name = "PassButton";
                    GameObject? button = name != null ? GameObject.Find(name) : null;
                    if (button != null && button.GetComponent<Button>().interactable)
                    { if (TryRaycastAndClick(button, out _)) acted = decision.DecisionId; }
                }
                yield return null;
            }
            var offer = presenter.LatestView?.Own?.Cheat?.BeamSwap;
            result.phase5Offer = offer != null && presenter.LatestView?.Own?.LocalWallPositions != null && v3.IsWallOpen;
            if (!result.phase5Offer || offer == null) { failure[0] = "PHASE5_OFFER_NOT_POSITIONED"; yield break; }
            displayed.Clear();
            PlayerTableV3Mapper.BuildDisplayedClosedTiles(presenter.LatestView!.Own!, presenter.IsHandSortEnabled, displayed);
            int selectedHand = -1;
            for (int i = 0; i < displayed.Count && selectedHand < 0; i++)
                foreach (uint allowed in offer.SelectableHandTileIds) if (allowed == displayed[i]) { selectedHand = i; break; }
            hand = selectedHand >= 0 ? v3.GetOwnSlotObject(selectedHand) : null;
            if (hand == null || !TryRaycastAndClick(hand, out failure[0])) { if (failure[0].Length == 0) failure[0] = "PHASE5_HAND_MISSING"; yield break; }
            yield return null;
            V3WallSlot? target = null;
            foreach (var candidate in v3.CurrentState!.WallSlots)
                if (candidate.Selectable && candidate.CandidateId == offer.Candidates[0].CandidateId) { target = candidate; break; }
            string targetName = target == null ? string.Empty : target.Kind == 1 ? "WallCell_" + (target.Column * 4 + target.Row) : "WallSpecial_" + (target.Kind == 2 ? target.Index : 14 + target.Index);
            GameObject? targetGo = target == null ? null : v3.transform.Find("V3WallPanel/" + targetName)?.gameObject;
            if (targetGo == null || !TryRaycastAndClick(targetGo, out failure[0])) { if (failure[0].Length == 0) failure[0] = "PHASE5_TARGET_MISSING"; yield break; }
            result.phase5Selected = false;
            foreach (var slot in v3.CurrentState!.WallSlots)
                if (slot.Kind == target!.Kind && slot.Index == target.Index && slot.CandidateId == target.CandidateId && slot.Selected)
                { result.phase5Selected = true; break; }
            if (!result.phase5Selected) { failure[0] = "PHASE5_SELECTION_NOT_REFLECTED"; yield break; }
            result.phase5NoOverlap = result.phase5NoOverlap && presenter.WallStatusOverlaysSuppressed;
            if (!result.phase5NoOverlap) { failure[0] = "PHASE5_OFFER_OVERLAP"; yield break; }
            yield return new WaitForEndOfFrame();
            CaptureFrame(Path.Combine(evidenceDir, "phase5-real-beam-selected.png"));
            SessionCoordinator? coordinator = app.Composition.SessionCoordinator;
            if (coordinator == null) { failure[0] = "PHASE5_COORDINATOR_MISSING"; yield break; }
            bool applied = false;
            void OnBeamReceipt(object? sender, TableReceiptResolvedEventArgs e)
            { if (e.Command.Kind == CommandKind.SubmitBeamSwapChoice && e.Resolution.ReceiptStatus == ReceiptStatus.Applied) applied = true; }
            coordinator.ReceiptResolved += OnBeamReceipt;
            var confirm = v3.transform.Find("V3WallPanel/WallConfirm")?.gameObject;
            if (confirm == null || !TryRaycastAndClick(confirm, out failure[0]))
            { coordinator.ReceiptResolved -= OnBeamReceipt; if (failure[0].Length == 0) failure[0] = "PHASE5_CONFIRM_MISSING"; yield break; }
            deadline = Time.realtimeSinceStartup + 15f;
            while (Time.realtimeSinceStartup < deadline && (!applied || presenter.LatestView?.Own?.Cheat?.BeamSwap != null)) yield return null;
            coordinator.ReceiptResolved -= OnBeamReceipt;
            result.phase5Applied = applied && presenter.LatestView?.Own?.Cheat?.BeamSwap == null;
            if (!result.phase5Applied) { failure[0] = "PHASE5_RECEIPT_OR_PROJECTION_MISSING"; yield break; }
            yield return new WaitForEndOfFrame();
            CaptureFrame(Path.Combine(evidenceDir, "phase5-real-beam-resolved.png"));
        }

        [Serializable]
        private sealed class V3Phase4SmokeResult
        {
            public string status = "FAIL";
            public string failure = string.Empty;
            public string negativeProbeMode = string.Empty;
            public string round1Id = string.Empty;
            public string round2Id = string.Empty;
            public string round3Id = string.Empty;
            public bool realTileMarkSubmitted;
            public string tileMarkRequestId = string.Empty;
            public bool realTileMarkReceiptApplied;
            public int realTileMarkRiverTileId = -1;
            public int realTileMarkRiverIndex = -1;
            public bool realTileMarkRiverTracked;
            public bool realSleeveTriggerPointReached;
            public bool realSleeveBloomOffered;
            public bool realSleeveCardClicked;
            public string sleeveRequestId = string.Empty;
            public bool realSleeveReceiptApplied;
            public int realSleeveExpectedCost;
            public int realSleeveActualCost;
            public bool realSleeveCostVerified;
            public int realSleeveExpectedEntityId = -1;
            public int realSleeveActualEntityId = -1;
            public bool realSleeveEntityVerified;
            public string realSleevePostStateKind = string.Empty;
            public bool realSleeveChoiceExactResultVerified;
            public bool realOppLeftBubbleShown;
            public bool realOppTopBubbleShown;
            public bool realOppRightBubbleShown;
            public bool realOppScreenHitsAndAntiPenetrationVerified;
            public bool realOppDiscardAutoClosedBubble;
            public bool realBubbleUiLayoutClear;
            public bool roundChangeBubbleCleanupVerified;
            public bool returnedToMenu;
            public string[] screenshots = Array.Empty<string>();
        }

        private IEnumerator RunLocalLiteV3Phase4SmokeSequence(string evidenceDir, string? negMode = null)
        {
            Directory.CreateDirectory(evidenceDir);
            var result = new V3Phase4SmokeResult { negativeProbeMode = negMode ?? string.Empty };
            var shots = new List<string>();
            AppRoot? app = AppRoot.Instance;
            LocalTableChannelFactory? factory = app?.Composition.ChannelFactory as LocalTableChannelFactory;
            string failure = app == null || factory == null || !app.Composition.Config.localLiteMode
                ? "LITE_V3_PHASE4_CONTEXT_UNAVAILABLE"
                : string.Empty;

            if (failure.Length == 0)
            {
                LocalTableChannelFactory.SetMatchFixtureForTest(
                    Mahjong.LocalHost.LocalMatchFixtureKind.TileMarkCrossRoundTrackingV1);
                float menuDeadline = Time.realtimeSinceStartup + 20f;
                while (app!.Router.CurrentScene != SceneId.Menu && Time.realtimeSinceStartup < menuDeadline)
                    yield return null;
                yield return null;
                Canvas.ForceUpdateCanvases();

                GameObject? lenBtn = GameObject.Find("LocalLiteMatchLengthButton");
                if (lenBtn != null)
                {
                    string lenLabel = ReadUiLabelText(lenBtn);
                    if (lenLabel.Contains("Hanchan", StringComparison.OrdinalIgnoreCase) ||
                        lenLabel.Contains("半庄", StringComparison.Ordinal))
                    {
                        TryRaycastAndClick(lenBtn, out _);
                        yield return null;
                    }
                }

                GameObject? playBtn = GameObject.Find("PlayButton");
                if (playBtn == null || !TryRaycastAndClick(playBtn, out failure))
                {
                    if (failure.Length == 0) failure = "MENU_PLAY_BUTTON_MISSING";
                }
                else
                {
                var r1ConfirmErr = new string[1];
                yield return WaitAndClickOpeningConfirm(1, r1ConfirmErr);
                if (r1ConfirmErr[0].Length > 0)
                {
                    failure = r1ConfirmErr[0];
                }
                }
            }

            TablePresenter? presenter = null;
            V3TableView? v3 = null;
            if (failure.Length == 0)
            {
                float tableDeadline = Time.realtimeSinceStartup + 45f;
                while (Time.realtimeSinceStartup < tableDeadline)
                {
                    if (app!.Router.CurrentScene == SceneId.Table)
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
                yield return null;
                Canvas.ForceUpdateCanvases();
                v3 = presenter?.V3TableView;
                if (presenter == null || !presenter.IsV3TableActive || v3 == null)
                    failure = "V3_TABLE_NOT_READY";
            }

            SessionCoordinator? coordinator = app?.Composition.SessionCoordinator;
            long ptsBeforeSleeveTrigger = 0;
            var submittedByKind = new List<(string RequestId, CommandKind Kind)>();
            var resolvedReceipts = new Dictionary<string, (CommandKind Kind, OutboxDisposition Disposition, Mahjong.Contracts.ReceiptStatus ReceiptStatus)>(StringComparer.Ordinal);
            void OnP4Intent(TableCommandIntent intent)
            {
                if (intent?.Command != null)
                {
                    submittedByKind.Add((intent.Command.RequestId.Value, intent.Command.Kind));
                }
            }
            void OnP4Receipt(object? sender, TableReceiptResolvedEventArgs e)
            {
                // Real negative input mutation: missing_receipt suppresses the authoritative
                // SleeveBloom receipt resolution delivered to the verification collector.
                if (string.Equals(negMode, "missing_receipt", StringComparison.OrdinalIgnoreCase) &&
                    (e.Command.Kind == CommandKind.SubmitSleeveBloomChoice ||
                     e.Command.Kind == CommandKind.SubmitSleeveBloomOffTurnChoice))
                {
                    return;
                }
                resolvedReceipts[e.Command.RequestId] = (e.Command.Kind, e.Resolution.Disposition, e.Resolution.ReceiptStatus);
            }

            if (coordinator == null && failure.Length == 0)
            {
                failure = "SESSION_COORDINATOR_MISSING";
            }

            TablePresenter? hookedPresenter = null;
            if (failure.Length == 0)
            {
                coordinator!.ReceiptResolved += OnP4Receipt;
                presenter!.IntentSubmitted += OnP4Intent;
                hookedPresenter = presenter;
            }

            try
            {
                // Round 1: Real TileMark ({0u, 1u, 19u, 32u}) + SleeveBloom + River tracking
                if (failure.Length == 0)
                {
                    var markView = presenter!.LatestView!;
                    result.round1Id = markView.Identity.RoundId;
                    long ptsBefore = markView.Own!.Cheat!.CheatPoints;
                    GameObject? markBtn = GameObject.Find("TileMarkButton");
                    if (markBtn == null || !TryRaycastAndClick(markBtn, out failure))
                    {
                        if (failure.Length == 0) failure = "TILE_MARK_BUTTON_CLICK_FAILED";
                    }
                    else
                    {
                        yield return null;
                        Canvas.ForceUpdateCanvases();
                        uint[] targetIds = { 0u, 1u, 19u, 32u };
                        var closed = new List<uint>();
                        PlayerTableV3Mapper.BuildDisplayedClosedTiles(markView.Own, presenter.IsHandSortEnabled, closed);
                        var pickSlots = new List<int>(4);
                        for (int t = 0; t < targetIds.Length; t++)
                        {
                            int sIdx = closed.IndexOf(targetIds[t]);
                            if (sIdx < 0 && markView.Own.DrawnTileId == targetIds[t])
                            {
                                sIdx = closed.Count;
                            }
                            if (sIdx >= 0) pickSlots.Add(sIdx);
                        }
                        if (pickSlots.Count != 4)
                        {
                            failure = "FIXTURE_R1_TARGET_TILES_MISSING";
                        }
                        else
                        {
                            for (int i = 0; i < pickSlots.Count; i++)
                            {
                                TryRaycastAndClick(v3!.GetOwnSlotObject(pickSlots[i])!, out _);
                                yield return null;
                            }
                            Canvas.ForceUpdateCanvases();
                            yield return new WaitForEndOfFrame();
                            string shot1 = Path.Combine(evidenceDir, "01-v3-real-tilemark-preselect.png");
                            CaptureFrame(shot1);
                            shots.Add(shot1);

                            int intentsBeforeMark = submittedByKind.Count;
                            GameObject? confirmMark = GameObject.Find("ConfirmTileMarkButton");
                            if (confirmMark == null || !TryRaycastAndClick(confirmMark, out failure))
                            {
                                if (failure.Length == 0) failure = "CONFIRM_TILE_MARK_FAILED";
                            }
                            else
                            {
                                string? markReqId = null;
                                float ackWait = Time.realtimeSinceStartup + 15f;
                                while (Time.realtimeSinceStartup < ackWait)
                                {
                                    for (int idx = intentsBeforeMark; idx < submittedByKind.Count; idx++)
                                    {
                                        if (submittedByKind[idx].Kind == CommandKind.SubmitTileMark)
                                        {
                                            markReqId = submittedByKind[idx].RequestId;
                                        }
                                    }
                                    bool receiptOk = markReqId != null &&
                                                     resolvedReceipts.TryGetValue(markReqId, out var markRec) &&
                                                     (markRec.Disposition == OutboxDisposition.Applied ||
                                                      markRec.ReceiptStatus == Mahjong.Contracts.ReceiptStatus.Applied);
                                    if (receiptOk &&
                                        (presenter.LatestView?.Own?.Cheat?.CheatPoints ?? ptsBefore) == ptsBefore - 1 &&
                                        presenter.InteractionState.Pending == null)
                                    {
                                        result.tileMarkRequestId = markReqId!;
                                        result.realTileMarkReceiptApplied = true;
                                        result.realTileMarkSubmitted = true;
                                        break;
                                    }
                                    yield return null;
                                }

                                if (!result.realTileMarkSubmitted)
                                {
                                    failure = "TILE_MARK_NOT_CONFIRMED";
                                }
                                else
                                {
                                    // Arm SleeveBloom unless negative probe intentionally tests missing_offer
                                    ptsBeforeSleeveTrigger = presenter.LatestView!.Own!.Cheat!.CheatPoints;
                                    if (!string.Equals(negMode, "missing_offer", StringComparison.OrdinalIgnoreCase))
                                    {
                                        GameObject? sleeveBtn = GameObject.Find("SleeveBloomButton");
                                        if (sleeveBtn != null &&
                                            presenter.LatestView!.Own!.Cheat!.LifecycleMode == PlayerCheatLifecycleMode.RuntimeArming)
                                        {
                                            TryRaycastAndClick(sleeveBtn, out _);
                                            float armWait = Time.realtimeSinceStartup + 10f;
                                            while (Time.realtimeSinceStartup < armWait &&
                                                   (presenter.LatestView?.Own?.Cheat?.ArmedCheatKind != PlayerArmedDrawCheatKind.SleeveBloom ||
                                                    presenter.InteractionState.Pending != null))
                                            {
                                                yield return null;
                                            }
                                            if (presenter.LatestView?.Own?.Cheat?.ArmedCheatKind != PlayerArmedDrawCheatKind.SleeveBloom)
                                            {
                                                failure = "SLEEVE_BLOOM_ARM_NOT_CONFIRMED";
                                            }
                                        }
                                    }

                                    if (failure.Length == 0)
                                    {
                                        ulong riverStateVersion = 0;
                                        var curClosed = new List<uint>();
                                        PlayerTableV3Mapper.BuildDisplayedClosedTiles(presenter.LatestView!.Own!, presenter.IsHandSortEnabled, curClosed);
                                        int dSlot = curClosed.IndexOf(32u);
                                        if (dSlot < 0 && presenter.LatestView.Own.DrawnTileId == 32u) dSlot = curClosed.Count;
                                        int ownAbsSeat = presenter.LatestView!.Identity.Seat;
                                        int expectedRiverIdx = presenter.LatestView.Seat(ownAbsSeat)?.Discards.Count ?? 0;

                                        GameObject dGo = v3!.GetOwnSlotObject(dSlot)!;
                                        TryRaycastAndClick(dGo, out _);
                                        yield return null;
                                        if (presenter.InteractionState.Selection.HasSelection)
                                            TryRaycastAndClick(dGo, out _);

                                        float riverWait = Time.realtimeSinceStartup + 15f;
                                        while (Time.realtimeSinceStartup < riverWait)
                                        {
                                            var discardsNow = presenter.LatestView?.Seat(ownAbsSeat)?.Discards;
                                            var pub0 = v3.CurrentState?.Public[0];
                                            bool metaOk = false;
                                            if (presenter.LatestView?.Own?.Cheat?.TileMark != null)
                                            {
                                                foreach (var grp in presenter.LatestView.Own.Cheat.TileMark.Groups)
                                                {
                                                    foreach (var mt in grp.Tiles)
                                                    {
                                                        if (mt.TileId == 32u &&
                                                            string.Equals(mt.Area, "DISCARD", StringComparison.Ordinal) &&
                                                            mt.Seat == ownAbsSeat &&
                                                            mt.RiverPosition == (uint)expectedRiverIdx)
                                                        {
                                                            metaOk = true;
                                                            break;
                                                        }
                                                    }
                                                }
                                            }
                                            if (metaOk &&
                                                discardsNow != null &&
                                                discardsNow.Count > expectedRiverIdx &&
                                                discardsNow[expectedRiverIdx].TileId == 32u &&
                                                pub0 != null &&
                                                pub0.RiverMarked.Count > expectedRiverIdx &&
                                                pub0.RiverMarked[expectedRiverIdx])
                                            {
                                                result.realTileMarkRiverTileId = 32;
                                                result.realTileMarkRiverIndex = expectedRiverIdx;
                                                result.realTileMarkRiverTracked = true;
                                                riverStateVersion = presenter.LatestView!.Identity.StateVersion;
                                                break;
                                            }
                                            yield return null;
                                        }
                                        yield return null;
                                        Canvas.ForceUpdateCanvases();
                                        yield return new WaitForEndOfFrame();
                                        string shot2 = Path.Combine(evidenceDir, "02-v3-real-tilemark-confirmed-river.png");
                                        CaptureFrame(shot2);
                                        shots.Add(shot2);

                                        if (result.realTileMarkRiverTracked &&
                                            string.Equals(negMode, "missing_offer", StringComparison.OrdinalIgnoreCase))
                                        {
                                            float drawTurnWait = Time.realtimeSinceStartup + 12f;
                                            while (Time.realtimeSinceStartup < drawTurnWait)
                                            {
                                                var curDraw = presenter.LatestView;
                                                if (curDraw != null &&
                                                    curDraw.Identity.StateVersion > riverStateVersion &&
                                                    curDraw.Board.CurrentSeat == ownAbsSeat &&
                                                    curDraw.Own?.DrawnTileId.HasValue == true)
                                                {
                                                    result.realSleeveTriggerPointReached = true;
                                                    break;
                                                }
                                                yield return null;
                                            }
                                        }
                                    }
                                }
                            }
                        }
                    }
                }

                // Wait for SleeveBloom offer & click preview card with RequestId + cost + post-state binding
                if (failure.Length == 0)
                {
                    float sleeveWait = Time.realtimeSinceStartup + (string.Equals(negMode, "missing_offer", StringComparison.OrdinalIgnoreCase) ? 2f : 35f);
                    uint expectedTargetTileId = 0;
                    long ptsBeforeSleeve = 0;
                    bool expectedWasOffTurn = false;
                    int intentsBeforeSleeve = 0;
                    while (Time.realtimeSinceStartup < sleeveWait)
                    {
                        var cur = presenter!.LatestView;
                        var sl = cur?.Own?.Cheat?.ImmediateSleeveBloom ?? cur?.Own?.Cheat?.OffTurnSleeveBloom;
                        if (sl != null && sl.SecondTileId.HasValue)
                        {
                            result.realSleeveTriggerPointReached = true;
                            yield return null;
                            Canvas.ForceUpdateCanvases();
                            yield return new WaitForEndOfFrame();
                            string shot3 = Path.Combine(evidenceDir, "03-v3-real-sleeve-offer.png");
                            CaptureFrame(shot3);
                            shots.Add(shot3);
                            result.realSleeveBloomOffered = true;
                            expectedTargetTileId = sl.SecondTileId.Value;
                            result.realSleeveExpectedEntityId = (int)expectedTargetTileId;
                            ptsBeforeSleeve = cur!.Own!.Cheat!.CheatPoints;
                            result.realSleeveExpectedCost = 10;
                            expectedWasOffTurn = sl.IsOffTurn;
                            intentsBeforeSleeve = submittedByKind.Count;

                            // Negative probe wrong_entity genuinely clicks First card instead of expected Second card
                            string clickCardName = string.Equals(negMode, "wrong_entity", StringComparison.OrdinalIgnoreCase)
                                ? "V3SleevePreviewCard_0"
                                : "V3SleevePreviewCard_1";
                            GameObject? cardGo = GameObject.Find(clickCardName);
                            if (cardGo != null && cardGo.activeInHierarchy && TryRaycastAndClick(cardGo, out _))
                            {
                                result.realSleeveCardClicked = true;
                            }
                            break;
                        }
                        yield return null;
                    }

                    if (result.realSleeveBloomOffered && result.realSleeveCardClicked)
                    {
                        string? sleeveReqId = null;
                        float swapDoneWait = Time.realtimeSinceStartup + (string.Equals(negMode, "missing_receipt", StringComparison.OrdinalIgnoreCase) ? 5f : 12f);
                        while (Time.realtimeSinceStartup < swapDoneWait)
                        {
                            for (int idx = intentsBeforeSleeve; idx < submittedByKind.Count; idx++)
                            {
                                if (submittedByKind[idx].Kind == CommandKind.SubmitSleeveBloomChoice ||
                                    submittedByKind[idx].Kind == CommandKind.SubmitSleeveBloomOffTurnChoice)
                                {
                                    sleeveReqId = submittedByKind[idx].RequestId;
                                }
                            }
                            var curAfter = presenter!.LatestView;
                            if (sleeveReqId != null)
                            {
                                result.sleeveRequestId = sleeveReqId;
                                if (resolvedReceipts.TryGetValue(sleeveReqId, out var rec) &&
                                    (rec.Disposition == OutboxDisposition.Applied ||
                                     rec.ReceiptStatus == Mahjong.Contracts.ReceiptStatus.Applied))
                                {
                                    result.realSleeveReceiptApplied = true;
                                }
                            }
                            bool offerCleared = curAfter?.Own?.Cheat?.ImmediateSleeveBloom == null &&
                                                curAfter?.Own?.Cheat?.OffTurnSleeveBloom == null &&
                                                presenter.InteractionState.Pending == null;
                            if (offerCleared && curAfter?.Own != null)
                            {
                                int triggerCharge = (int)(ptsBeforeSleeveTrigger - ptsBeforeSleeve);
                                bool noExtraCharge = curAfter.Own.Cheat!.CheatPoints == ptsBeforeSleeve;
                                result.realSleeveActualCost = triggerCharge;
                                bool costMatched = triggerCharge == result.realSleeveExpectedCost && noExtraCharge;
                                result.realSleeveCostVerified = costMatched;
                                bool postMatched;
                                int actualEntity = -1;
                                if (expectedWasOffTurn)
                                {
                                    result.realSleevePostStateKind = "OffTurnReservation";
                                    if (curAfter.Own.Cheat.SleeveBloomReservation != null)
                                    {
                                        actualEntity = (int)curAfter.Own.Cheat.SleeveBloomReservation.TileId;
                                    }
                                    postMatched = curAfter.Own.Cheat.SleeveBloomReservation?.TileId == expectedTargetTileId;
                                }
                                else
                                {
                                    result.realSleevePostStateKind = "ImmediateDraw";
                                    if (curAfter.Own.DrawnTileId.HasValue)
                                    {
                                        actualEntity = (int)curAfter.Own.DrawnTileId.Value;
                                    }
                                    postMatched = curAfter.Own.DrawnTileId == expectedTargetTileId &&
                                                  curAfter.Own.Cheat.SleeveBloomReservation == null;
                                }
                                result.realSleeveActualEntityId = actualEntity;
                                result.realSleeveEntityVerified = actualEntity >= 0 && actualEntity == result.realSleeveExpectedEntityId;
                                result.realSleeveChoiceExactResultVerified = costMatched && postMatched;
                                if (result.realSleeveReceiptApplied && result.realSleeveChoiceExactResultVerified)
                                {
                                    break;
                                }
                                if (string.Equals(negMode, "wrong_entity", StringComparison.OrdinalIgnoreCase) &&
                                    result.realSleeveReceiptApplied &&
                                    result.realSleeveCostVerified &&
                                    !result.realSleeveEntityVerified)
                                {
                                    break;
                                }
                            }
                            yield return null;
                        }
                        if (result.realSleeveChoiceExactResultVerified)
                        {
                            yield return null;
                            Canvas.ForceUpdateCanvases();
                            yield return new WaitForEndOfFrame();
                            string shot4 = Path.Combine(evidenceDir, "04-v3-real-sleeve-resolved.png");
                            CaptureFrame(shot4);
                            shots.Add(shot4);
                        }
                    }
                }

                // Only continue into Round 2/3 when positive path succeeded cleanly so far.
                if (failure.Length == 0 &&
                    string.IsNullOrEmpty(negMode) &&
                    result.realSleeveReceiptApplied &&
                    result.realSleeveChoiceExactResultVerified)
                {
                    GameObject? r1Tsumo = null;
                    float r1TsumoWait = Time.realtimeSinceStartup + 15f;
                    while (Time.realtimeSinceStartup < r1TsumoWait)
                    {
                        r1Tsumo = GameObject.Find("TsumoButton");
                        if (r1Tsumo != null && r1Tsumo.activeInHierarchy && r1Tsumo.GetComponent<Button>().interactable)
                            break;
                        yield return null;
                    }
                    if (r1Tsumo != null) yield return null;
                    if (r1Tsumo == null || !r1Tsumo.activeInHierarchy || !TryRaycastAndClick(r1Tsumo, out failure))
                    {
                        if (failure.Length == 0) failure = "R1_TSUMO_BUTTON_FAILED";
                    }
                    else
                    {
                        float s1Wait = Time.realtimeSinceStartup + 20f;
                        while (Time.realtimeSinceStartup < s1Wait && app!.Router.CurrentScene != SceneId.Settlement)
                            yield return null;
                        if (app!.Router.CurrentScene != SceneId.Settlement)
                        {
                            failure = "R1_SETTLEMENT_NOT_OPENED";
                        }
                        else
                        {
                            if (hookedPresenter != null)
                            {
                                hookedPresenter.IntentSubmitted -= OnP4Intent;
                                hookedPresenter = null;
                            }

                            float s1Ready = Time.realtimeSinceStartup + 15f;
                            GameObject? contGo = null;
                            while (Time.realtimeSinceStartup < s1Ready)
                            {
                                var sp = UnityEngine.Object.FindFirstObjectByType<SettlementPresenter>();
                                contGo = GameObject.Find("LocalLiteRestartButton");
                                if (sp != null && !string.IsNullOrEmpty(sp.CurrentRoundInfoSummary) &&
                                    contGo != null && contGo.activeInHierarchy && contGo.GetComponent<Button>().interactable)
                                {
                                    break;
                                }
                                yield return null;
                            }
                            yield return null;
                            yield return new WaitForEndOfFrame();
                            Canvas.ForceUpdateCanvases();
                            if (contGo == null || !TryRaycastAndClick(contGo, out failure))
                            {
                                if (failure.Length == 0) failure = "R1_CONTINUE_FAILED";
                            }
                            else
                            {
                                var r2ConfirmErr = new string[1];
                                yield return WaitAndClickOpeningConfirm(2, r2ConfirmErr);
                                if (r2ConfirmErr[0].Length > 0)
                                {
                                    failure = r2ConfirmErr[0];
                                }
                            }
                        }
                    }
                }

                // Real Round 2: Authoritative OPPONENT_HAND Left {0u,1u}, Top {19u}, Right {32u} -> screen clicks -> AI discard 32u -> Tsumo -> Round 3 cleanup
                if (failure.Length == 0 && string.IsNullOrEmpty(negMode) && result.realSleeveChoiceExactResultVerified)
                {
                    TablePresenter? r2Presenter = null;
                    float r2Deadline = Time.realtimeSinceStartup + 30f;
                    while (Time.realtimeSinceStartup < r2Deadline)
                    {
                        if (app!.Router.CurrentScene == SceneId.Table)
                        {
                            r2Presenter = UnityEngine.Object.FindFirstObjectByType<TablePresenter>();
                            if (r2Presenter != null &&
                                r2Presenter.IsV3TableActive &&
                                r2Presenter.LatestView?.Own?.Cheat?.TileMark != null &&
                                r2Presenter.LatestView.Identity.RoundId != result.round1Id &&
                                r2Presenter.LatestView.Own.Decision != null)
                            {
                                break;
                            }
                        }
                        yield return null;
                    }
                    V3TableView? r2V3 = r2Presenter?.V3TableView;
                    if (r2Presenter == null || r2V3 == null)
                    {
                        failure = "R2_TABLE_NOT_READY";
                    }
                    else
                    {
                        yield return null;
                        Canvas.ForceUpdateCanvases();
                        result.round2Id = r2Presenter.LatestView!.Identity.RoundId;

                        bool TryClickRealOppSeatScreenPoint(int targetRelSeat)
                        {
                            if (r2V3.Graphic == null || !r2V3.Graphic.TryGetOpponentHandTableRect(targetRelSeat, out Rect r, padding: 0f))
                                return false;
                            Canvas? cv = r2V3.GetComponentInParent<Canvas>();
                            Camera? cam = cv != null && cv.renderMode != RenderMode.ScreenSpaceOverlay ? cv.worldCamera : null;
                            Vector2 uv = new Vector2(Mathf.Clamp01(r.center.x / 1080f), Mathf.Clamp01(1f - r.center.y / 600f));
                            Rect gr = r2V3.Graphic.rectTransform.rect;
                            Vector2 lp = new Vector2(Mathf.Lerp(gr.xMin, gr.xMax, uv.x), Mathf.Lerp(gr.yMin, gr.yMax, uv.y));
                            Vector2 sp = RectTransformUtility.WorldToScreenPoint(cam, r2V3.Graphic.rectTransform.TransformPoint(lp));
                            var pd = new PointerEventData(EventSystem.current) { position = sp };
                            var list = new List<RaycastResult>();
                            EventSystem.current.RaycastAll(pd, list);
                            if (list.Count == 0 || list[0].gameObject.name != $"V3OpponentAnchor_{targetRelSeat}") return false;
                            ExecuteEvents.ExecuteHierarchy(list[0].gameObject, pd, ExecuteEvents.pointerClickHandler);
                            return true;
                        }

                        bool leftHit = TryClickRealOppSeatScreenPoint(1);
                        yield return null;
                        Canvas.ForceUpdateCanvases();
                        yield return new WaitForEndOfFrame();
                        result.realOppLeftBubbleShown = leftHit && r2V3.IsOpponentBubbleOpen && r2V3.OpenOpponentBubbleSeat == 1 && r2V3.VisibleOpponentBubbleTileCount == 2;
                        string shot5 = Path.Combine(evidenceDir, "05-v3-real-opp-left-flipped-bubble.png");
                        CaptureFrame(shot5);
                        shots.Add(shot5);

                        bool antiPen = false;
                        bool layoutOk = false;
                        if (r2V3.OpponentBubbleRect != null)
                        {
                            Canvas? cv = r2V3.GetComponentInParent<Canvas>();
                            Camera? cam = cv != null && cv.renderMode != RenderMode.ScreenSpaceOverlay ? cv.worldCamera : null;
                            Vector2 bCenter = RectTransformUtility.WorldToScreenPoint(cam, r2V3.OpponentBubbleRect.TransformPoint(r2V3.OpponentBubbleRect.rect.center));
                            var bHits = new List<RaycastResult>();
                            EventSystem.current.RaycastAll(new PointerEventData(EventSystem.current) { position = bCenter }, bHits);
                            antiPen = bHits.Count > 0 && (bHits[0].gameObject == r2V3.GetOpponentBubbleObject() || bHits[0].gameObject.transform.IsChildOf(r2V3.OpponentBubbleRect));
                            var tRt = r2V3.GetOpponentBubbleObject()?.transform.Find("Title") as RectTransform;
                            var cRt = r2V3.GetOpponentBubbleObject()?.transform.Find("V3OpponentBubbleCloseButton") as RectTransform;
                            if (tRt != null && cRt != null)
                            {
                                float bTop = r2V3.OpponentBubbleRect.anchoredPosition.y + r2V3.OpponentBubbleRect.rect.yMax;
                                layoutOk = bTop <= 182f && (tRt.anchoredPosition.x + tRt.rect.xMax) < (r2V3.OpponentBubbleRect.rect.width + cRt.anchoredPosition.x - cRt.rect.width + 1f);
                            }
                        }
                        result.realBubbleUiLayoutClear = layoutOk;

                        bool topHit = TryClickRealOppSeatScreenPoint(2);
                        yield return null;
                        Canvas.ForceUpdateCanvases();
                        yield return new WaitForEndOfFrame();
                        result.realOppTopBubbleShown = topHit && r2V3.IsOpponentBubbleOpen && r2V3.OpenOpponentBubbleSeat == 2 && r2V3.VisibleOpponentBubbleTileCount == 1;
                        string shot6 = Path.Combine(evidenceDir, "06-v3-real-opp-top-flipped-bubble.png");
                        CaptureFrame(shot6);
                        shots.Add(shot6);

                        bool rightHit = TryClickRealOppSeatScreenPoint(3);
                        yield return null;
                        Canvas.ForceUpdateCanvases();
                        yield return new WaitForEndOfFrame();
                        result.realOppRightBubbleShown = rightHit && r2V3.IsOpponentBubbleOpen && r2V3.OpenOpponentBubbleSeat == 3 && r2V3.VisibleOpponentBubbleTileCount == 1;
                        string shot7 = Path.Combine(evidenceDir, "07-v3-real-opp-right-flipped-bubble.png");
                        CaptureFrame(shot7);
                        shots.Add(shot7);
                        result.realOppScreenHitsAndAntiPenetrationVerified = leftHit && topHit && rightHit && antiPen;

                        // Discard safe 123u -> Seat 1 discards 32u -> Right bubble auto-closes & Right RiverMarked[0] marks
                        GameObject safeSlotGo = r2V3.GetOwnSlotObject(r2V3.ActiveOwnSlotCount - 1)!;
                        TryRaycastAndClick(safeSlotGo, out _);
                        yield return null;
                        if (r2Presenter.InteractionState.Selection.HasSelection)
                            TryRaycastAndClick(safeSlotGo, out _);

                        float r2DiscWait = Time.realtimeSinceStartup + 20f;
                        while (Time.realtimeSinceStartup < r2DiscWait)
                        {
                            var rightDisc = r2Presenter.LatestView?.Seat(1)?.Discards;
                            var rightPub = r2V3.CurrentState?.Public[3];
                            if (rightDisc != null && rightDisc.Count > 0 && rightDisc[0].TileId == 32u &&
                                rightPub != null && rightPub.RiverMarked.Count > 0 && rightPub.RiverMarked[0] &&
                                !r2V3.IsOpponentBubbleOpen)
                            {
                                result.realOppDiscardAutoClosedBubble = true;
                                break;
                            }
                            yield return null;
                        }
                        yield return null;
                        Canvas.ForceUpdateCanvases();
                        yield return new WaitForEndOfFrame();
                        string shot8 = Path.Combine(evidenceDir, "08-v3-real-opp-right-discard-autoclose.png");
                        CaptureFrame(shot8);
                        shots.Add(shot8);

                        // Re-open Left bubble -> verify open -> Tsumo Round 2 -> Settlement -> Real Round 3 auto-closes Left bubble!
                        if (result.realOppDiscardAutoClosedBubble)
                        {
                            if (!TryClickRealOppSeatScreenPoint(1))
                            {
                                failure = "R2_REOPEN_LEFT_BUBBLE_CLICK_FAILED";
                            }
                            else
                            {
                                yield return null;
                                Canvas.ForceUpdateCanvases();
                                if (!r2V3.IsOpponentBubbleOpen || r2V3.OpenOpponentBubbleSeat != 1)
                                {
                                    failure = $"R2_REOPEN_LEFT_BUBBLE_NOT_OPEN:open={r2V3.IsOpponentBubbleOpen}:seat={r2V3.OpenOpponentBubbleSeat}";
                                }
                            }
                        }
                        if (failure.Length == 0 && result.realOppDiscardAutoClosedBubble)
                        {
                            float t2Wait = Time.realtimeSinceStartup + 15f;
                            GameObject? t2Go = null;
                            while (Time.realtimeSinceStartup < t2Wait)
                            {
                                t2Go = GameObject.Find("TsumoButton");
                                if (t2Go != null && t2Go.activeInHierarchy && t2Go.GetComponent<Button>().interactable)
                                    break;
                                yield return null;
                            }
                            if (t2Go != null) yield return null;
                            if (t2Go == null || !TryRaycastAndClick(t2Go, out failure))
                            {
                                if (failure.Length == 0) failure = "R2_TSUMO_BUTTON_FAILED";
                            }
                            else
                            {
                                float s2Wait = Time.realtimeSinceStartup + 20f;
                                while (Time.realtimeSinceStartup < s2Wait && app!.Router.CurrentScene != SceneId.Settlement)
                                    yield return null;
                                if (app!.Router.CurrentScene != SceneId.Settlement)
                                {
                                    failure = "R2_SETTLEMENT_NOT_OPENED";
                                }
                                else
                                {
                                    float s2Ready = Time.realtimeSinceStartup + 15f;
                                    GameObject? cont2 = null;
                                    while (Time.realtimeSinceStartup < s2Ready)
                                    {
                                        var sp = UnityEngine.Object.FindFirstObjectByType<SettlementPresenter>();
                                        cont2 = GameObject.Find("LocalLiteRestartButton");
                                        if (sp != null && !string.IsNullOrEmpty(sp.CurrentRoundInfoSummary) &&
                                            cont2 != null && cont2.activeInHierarchy && cont2.GetComponent<Button>().interactable)
                                        {
                                            break;
                                        }
                                        yield return null;
                                    }
                                    yield return null;
                                    Canvas.ForceUpdateCanvases();
                                    if (cont2 == null || !TryRaycastAndClick(cont2, out failure))
                                    {
                                        if (failure.Length == 0) failure = "R2_CONTINUE_FAILED";
                                    }
                                    else
                                    {
                                        var r3ConfirmErr = new string[1];
                                        yield return WaitAndClickOpeningConfirm(3, r3ConfirmErr);
                                        if (r3ConfirmErr[0].Length > 0)
                                        {
                                            failure = r3ConfirmErr[0];
                                        }
                                        else
                                        {
                                            TablePresenter? r3Presenter = null;
                                            float r3Deadline = Time.realtimeSinceStartup + 30f;
                                            while (Time.realtimeSinceStartup < r3Deadline)
                                            {
                                                if (app.Router.CurrentScene == SceneId.Table)
                                                {
                                                    r3Presenter = UnityEngine.Object.FindFirstObjectByType<TablePresenter>();
                                                    if (r3Presenter != null &&
                                                        r3Presenter.IsV3TableActive &&
                                                        r3Presenter.LatestView?.Identity.RoundId != result.round2Id &&
                                                        r3Presenter.LatestView?.Own?.Cheat?.TileMark != null)
                                                    {
                                                        break;
                                                    }
                                                }
                                                yield return null;
                                            }
                                            if (r3Presenter == null || r3Presenter.V3TableView == null)
                                            {
                                                failure = "R3_TABLE_NOT_READY";
                                            }
                                            else
                                            {
                                                yield return null;
                                                Canvas.ForceUpdateCanvases();
                                                yield return new WaitForEndOfFrame();
                                                result.round3Id = r3Presenter.LatestView!.Identity.RoundId;
                                                result.roundChangeBubbleCleanupVerified = !r3Presenter.V3TableView.IsOpponentBubbleOpen;
                                            }
                                        }
                                    }
                                }
                            }
                        }
                    }
                }
            }
            finally
            {
                if (hookedPresenter != null) hookedPresenter.IntentSubmitted -= OnP4Intent;
                if (coordinator != null) coordinator.ReceiptResolved -= OnP4Receipt;
                LocalTableChannelFactory.DisableMatchModeForTest();
            }

            if (failure.Length == 0 && app != null && app.Router.CurrentScene == SceneId.Table)
            {
                GameObject? backGo = GameObject.Find("BackButton");
                if (backGo == null)
                {
                    failure = "R3_BACK_BUTTON_MISSING";
                }
                else if (TryRaycastAndClick(backGo, out failure))
                {
                    float menuWait = Time.realtimeSinceStartup + 15f;
                    while (Time.realtimeSinceStartup < menuWait && app.Router.CurrentScene != SceneId.Menu)
                        yield return null;
                    result.returnedToMenu = app.Router.CurrentScene == SceneId.Menu;
                }
            }

            if (failure.Length == 0)
            {
                EvaluateV3Phase4SmokeGate(result, out failure);
            }

            result.status = failure.Length == 0 ? "PASS" : "FAIL";
            result.failure = failure;
            result.screenshots = shots.ToArray();
            try
            {
                File.WriteAllText(Path.Combine(evidenceDir, "v3-phase4-smoke-result.json"),
                    JsonUtility.ToJson(result, true) + "\n");
            }
            catch (Exception ex)
            {
                Debug.LogError("LOCAL_LITE_V3_PHASE4_SMOKE_JSON_WRITE_FAILED: " + ex.Message);
            }

            if (app != null)
            {
                Task<ShutdownResult> shutdown = app.Composition.ShutdownAsync("V3_PHASE4_SMOKE_DONE");
                float sdDeadline = Time.realtimeSinceStartup + 10f;
                while (!shutdown.IsCompleted && Time.realtimeSinceStartup < sdDeadline) yield return null;
            }
            if (result.status == "PASS")
                Debug.Log($"LOCAL_LITE_V3_PHASE4_SMOKE_PASS shots={shots.Count} sleeve={result.realSleeveBloomOffered}");
            else
                Debug.LogError("LOCAL_LITE_V3_PHASE4_SMOKE_FAILED: " + failure);
            Application.Quit(result.status == "PASS" ? 0 : 1);
        }

        private static void EvaluateV3Phase4SmokeGate(V3Phase4SmokeResult result, out string failure)
        {
            failure = string.Empty;
            if (!result.realTileMarkSubmitted ||
                !result.realTileMarkReceiptApplied ||
                !result.realTileMarkRiverTracked ||
                result.realTileMarkRiverTileId < 0 ||
                result.realTileMarkRiverIndex < 0 ||
                !result.realSleeveTriggerPointReached ||
                !result.realSleeveBloomOffered ||
                !result.realSleeveCardClicked ||
                !result.realSleeveReceiptApplied ||
                !result.realSleeveCostVerified ||
                !result.realSleeveEntityVerified ||
                !result.realSleeveChoiceExactResultVerified ||
                !result.realOppLeftBubbleShown ||
                !result.realOppTopBubbleShown ||
                !result.realOppRightBubbleShown ||
                !result.realOppScreenHitsAndAntiPenetrationVerified ||
                !result.realOppDiscardAutoClosedBubble ||
                !result.realBubbleUiLayoutClear ||
                !result.roundChangeBubbleCleanupVerified ||
                !result.returnedToMenu)
            {
                failure = $"INCOMPLETE_PHASE4_SMOKE:tm={result.realTileMarkSubmitted}:tmRcpt={result.realTileMarkReceiptApplied}:river={result.realTileMarkRiverTracked}({result.realTileMarkRiverTileId}@{result.realTileMarkRiverIndex}):triggerReached={result.realSleeveTriggerPointReached}:sleeveOffer={result.realSleeveBloomOffered}:card={result.realSleeveCardClicked}:sleeveRcpt={result.realSleeveReceiptApplied}:sleeveCost={result.realSleeveCostVerified}({result.realSleeveActualCost}/{result.realSleeveExpectedCost}):sleeveEnt={result.realSleeveEntityVerified}({result.realSleeveActualEntityId}/{result.realSleeveExpectedEntityId}):sleeveResult={result.realSleeveChoiceExactResultVerified}:oppL={result.realOppLeftBubbleShown}:oppT={result.realOppTopBubbleShown}:oppR={result.realOppRightBubbleShown}:hits={result.realOppScreenHitsAndAntiPenetrationVerified}:oppDiscClose={result.realOppDiscardAutoClosedBubble}:layout={result.realBubbleUiLayoutClear}:cleanup={result.roundChangeBubbleCleanupVerified}:menu={result.returnedToMenu}";
            }
        }

        private static string ReadUiLabelText(GameObject go)
        {
            var uiText = go.GetComponentInChildren<UnityEngine.UI.Text>(true);
            if (uiText != null && !string.IsNullOrEmpty(uiText.text)) return uiText.text;
            foreach (Component comp in go.GetComponentsInChildren<Component>(true))
            {
                if (comp == null) continue;
                var prop = comp.GetType().GetProperty("text",
                    System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.Public);
                if (prop != null && prop.PropertyType == typeof(string) &&
                    prop.GetValue(comp) is string s && !string.IsNullOrEmpty(s))
                    return s;
            }
            return string.Empty;
        }

        [Serializable]
        private sealed class V3SmokeStepOutcome
        {
            public bool RevokedWithoutSubmission;
            public bool StaleVersionRetry;
            public V3PendingActionAttempt? Attempt;
            public V3ReconciledActionEvidence? Evidence;
            public string Failure = string.Empty;
        }

        private IEnumerator ExecuteReconciledSmokeClick(
            TablePresenter presenter,
            V3RoundActionReconciler reconciler,
            PlayerTableViewState view,
            GameObject target,
            bool doubleClickTile,
            PlayerActionKind actionKind,
            string? expectedOptionId,
            ulong expectedEpoch,
            uint? expectedTileId,
            bool? expectedTsumogiri,
            string failurePrefix,
            V3SmokeStepOutcome outcome)
        {
            V3PreClickMarker marker = reconciler.CapturePreClickMarker(presenter);
            if (!TryRaycastAndClick(target, out string clickErr))
            {
                if (reconciler.IsAuthoritativelyRevokedWithoutSubmission(presenter, view, expectedOptionId, marker, out var revokedPre))
                {
                    Debug.Log($"V3_SMOKE_CLICK_REVOKED_PRE:action={actionKind}:{revokedPre}");
                    outcome.RevokedWithoutSubmission = true;
                    yield break;
                }
                outcome.Failure = clickErr;
                yield break;
            }

            if (doubleClickTile)
            {
                yield return null;
                Canvas.ForceUpdateCanvases();
                if (!TryRaycastAndClick(target, out clickErr))
                {
                    if (reconciler.IsAuthoritativelyRevokedWithoutSubmission(presenter, view, expectedOptionId, marker, out var revokedBetween))
                    {
                        Debug.Log($"V3_SMOKE_CLICK_REVOKED_MID:action={actionKind}:{revokedBetween}");
                        outcome.RevokedWithoutSubmission = true;
                        yield break;
                    }
                    outcome.Failure = clickErr;
                    yield break;
                }
            }

            V3PostClickStatus status = reconciler.TryBeginOrDetectRevocation(
                presenter, view, actionKind, expectedOptionId, expectedEpoch, expectedTileId, expectedTsumogiri, marker,
                out var attempt, out var revokedInfo, out var beginErr);
            if (status == V3PostClickStatus.RevokedWithoutSubmission)
            {
                Debug.Log($"V3_SMOKE_ACTION_REVOKED:action={actionKind}:{revokedInfo}");
                outcome.RevokedWithoutSubmission = true;
                yield break;
            }
            if (status == V3PostClickStatus.Failed)
            {
                outcome.Failure = beginErr;
                yield break;
            }

            float w = Time.realtimeSinceStartup + 10f;
            V3ReconciledActionEvidence? ev = null;
            string? recFail = null;
            while (Time.realtimeSinceStartup < w)
            {
                if (reconciler.TryReconcile(attempt!, presenter.LatestView, out ev, out recFail) && presenter.InteractionState.Pending == null) break;
                if (!string.IsNullOrEmpty(recFail)) break;
                yield return null;
            }
            if (actionKind == PlayerActionKind.Pass &&
                !string.IsNullOrEmpty(recFail) &&
                recFail!.StartsWith("RECEIPT_REJECTED:status=Rejected:reason=STALE_STATE_VERSION", StringComparison.Ordinal) &&
                presenter.LatestView?.Own?.Decision?.DecisionId == view.Own?.Decision?.DecisionId &&
                presenter.LatestView.Identity.StateVersion > view.Identity.StateVersion)
            {
                outcome.StaleVersionRetry = true;
                yield break;
            }
            if (ev == null || !string.IsNullOrEmpty(recFail))
            {
                outcome.Failure = $"{failurePrefix}:{recFail ?? "TIMEOUT"}";
                yield break;
            }
            outcome.Attempt = attempt;
            outcome.Evidence = ev;
        }

        private sealed class V3RoundSmokeResult
        {
            public string status = "FAIL";
            public string failure = string.Empty;
            public string roundId = string.Empty;
            public string settlementRoundId = string.Empty;
            public string finalPhase = string.Empty;
            public int discardsSubmitted;
            public int tsumogiriCount;
            public int tedashiCount;
            public int passesSubmitted;
            public int drawConfirmations;
            public bool sortToggleTested;
            public bool cancelSelectionTested;
            public bool fallbackTested;
            public bool roundEndObserved;
            public bool settlementOpened;
            public bool settlementRoundMatched;
            public string[] confirmedActions = Array.Empty<string>();
            public string[] screenshots = Array.Empty<string>();
        }

        private bool TryRaycastAndClick(GameObject target, out string error)
        {
            error = string.Empty;
            if (target == null || !target.activeInHierarchy)
            {
                error = "TARGET_INACTIVE:" + (target != null ? target.name : "null");
                return false;
            }
            Canvas? canvas = target.GetComponentInParent<Canvas>();
            Camera? cam = canvas != null && canvas.renderMode != RenderMode.ScreenSpaceOverlay ? canvas.worldCamera : null;
            var rt = target.GetComponent<RectTransform>();
            if (rt == null)
            {
                error = "TARGET_NO_RECT:" + target.name;
                return false;
            }
            Canvas.ForceUpdateCanvases();
            Vector2 screenPos = RectTransformUtility.WorldToScreenPoint(cam, rt.TransformPoint(rt.rect.center));
            if (_smokeInputOverride)
            {
                UiInputLifecycle.Instance.OnResume();
                UiInputLifecycle.Instance.OnFocusGained();
                (target.GetComponentInParent<TablePresenter>() ?? UnityEngine.Object.FindFirstObjectByType<TablePresenter>())
                    ?.ClearSmokeFocusSuspensionForInputOverride();
            }
            var ped = new PointerEventData(EventSystem.current)
            {
                position = screenPos,
                pointerId = -1,
                button = PointerEventData.InputButton.Left,
                eligibleForClick = true
            };
            var results = new List<RaycastResult>();
            EventSystem.current.RaycastAll(ped, results);
            if (results.Count == 0 || (results[0].gameObject != target && !results[0].gameObject.transform.IsChildOf(target.transform)))
            {
                string hitName = results.Count > 0 ? results[0].gameObject.name : "none";
                error = $"RAYCAST_BLOCKED:{target.name}:hit={hitName}:pos={screenPos}";
                return false;
            }
            ExecuteEvents.Execute(target, ped, ExecuteEvents.pointerDownHandler);
            ExecuteEvents.Execute(target, ped, ExecuteEvents.pointerUpHandler);
            ExecuteEvents.Execute(target, ped, ExecuteEvents.pointerClickHandler);
            return true;
        }

        private IEnumerator WaitAndClickOpeningConfirm(int roundNumber, string[] errorOut)
        {
            errorOut[0] = string.Empty;
            float deadline = Time.realtimeSinceStartup + 10f;
            LocalLiteOpeningPreparationDialog? dialog = null;
            GameObject? confirmGo = null;
            GraphicRaycaster? dialogRaycaster = null;

            while (Time.realtimeSinceStartup < deadline)
            {
                dialog = UnityEngine.Object.FindFirstObjectByType<LocalLiteOpeningPreparationDialog>();
                if (dialog != null && dialog.gameObject.activeInHierarchy)
                {
                    Transform? t = dialog.transform.Find("OpeningChoiceConfirm");
                    if (t != null && t.gameObject.activeInHierarchy)
                    {
                        var btn = t.GetComponent<Button>();
                        var overlay = dialog.GetComponent<Canvas>();
                        dialogRaycaster = dialog.GetComponent<GraphicRaycaster>();
                        if (btn != null && btn.interactable &&
                            overlay != null && overlay.enabled && overlay.overrideSorting && overlay.sortingOrder >= 1000 &&
                            dialogRaycaster != null && dialogRaycaster.enabled)
                        {
                            confirmGo = t.gameObject;
                            break;
                        }
                    }
                }
                yield return null;
            }

            if (dialog == null || confirmGo == null || dialogRaycaster == null)
            {
                errorOut[0] = $"R{roundNumber}_OPENING_CONFIRM_MISSING";
                yield break;
            }

            // Wait for at least one full frame render pass after dialog creation so nested
            // overrideSorting Canvas graphics receive non -1 raycast depths before RaycastAll.
            string lastError = string.Empty;
            for (int renderAttempt = 0; renderAttempt < 8; renderAttempt++)
            {
                yield return null;
                yield return new WaitForEndOfFrame();
                Canvas.ForceUpdateCanvases();

                if (dialog == null || !dialog.gameObject.activeInHierarchy ||
                    confirmGo == null || !confirmGo.activeInHierarchy)
                {
                    errorOut[0] = $"R{roundNumber}_OPENING_CONFIRM_CLOSED_BEFORE_CLICK";
                    yield break;
                }

                Canvas? canvas = confirmGo.GetComponentInParent<Canvas>();
                Camera? cam = canvas != null && canvas.renderMode != RenderMode.ScreenSpaceOverlay ? canvas.worldCamera : null;
                var rt = confirmGo.GetComponent<RectTransform>();
                if (rt == null)
                {
                    errorOut[0] = $"TARGET_NO_RECT:{confirmGo.name}";
                    yield break;
                }

                Vector2 screenPos = RectTransformUtility.WorldToScreenPoint(cam, rt.TransformPoint(rt.rect.center));
                if (_smokeInputOverride)
                {
                    UiInputLifecycle.Instance.OnResume();
                    UiInputLifecycle.Instance.OnFocusGained();
                }
                var ped = new PointerEventData(EventSystem.current)
                {
                    position = screenPos,
                    pointerId = -1,
                    button = PointerEventData.InputButton.Left,
                    eligibleForClick = true
                };
                var results = new List<RaycastResult>();
                EventSystem.current.RaycastAll(ped, results);
                bool hitTarget = results.Count > 0 &&
                    results[0].module == dialogRaycaster &&
                    (results[0].gameObject == confirmGo || results[0].gameObject.transform.IsChildOf(confirmGo.transform));
                if (hitTarget)
                {
                    if (!TryRaycastAndClick(confirmGo, out string clickError))
                    {
                        errorOut[0] = clickError;
                    }
                    yield break;
                }

                string hitName = results.Count > 0 ? results[0].gameObject.name : "none";
                lastError = $"RAYCAST_BLOCKED:{confirmGo.name}:hit={hitName}:pos={screenPos}";
            }

            errorOut[0] = lastError.Length > 0 ? lastError : $"R{roundNumber}_OPENING_CONFIRM_NOT_HITTABLE";
        }

        private IEnumerator RunClubSmoke(string directory,string role)
        {
            Directory.CreateDirectory(directory);
            string error = "";
            void Fail(string reason)
            {
                Debug.LogError("CLUB_SMOKE_FAIL "+reason);
                Application.Quit(41);
            }
            bool half = role == "skunk" || role == "owl";
            var menu = new List<(string button, string shot)>
            {
                ("ClubSettings", "01-home"), ("ClubTimerToggle", "01-settings"),
                ("ClubTimerToggle", "01-auto"), ("ClubDone", "01-paused"),
                ("ClubRoles", "01-return"), ("ClubRole-"+(role=="snail"?"owl":"snail"), "02-roles"),
                ("ClubRole-"+role, "02-other"),
                ("ClubAccept", "03-selected"), ("ClubSolo", "04-menu"),
                ("ClubSeat1", "05-room"), ("ClubPick-snail", "05-picker"),
                ("ClubSeat2", "05-south"), ("ClubPick-owl", ""),
                ("ClubSeat2", ""), ("ClubPick-random", ""),
                ("ClubSeat3", ""), ("ClubName-2", ""),
                ("ClubSeat3", "05-before-cancel"), ("ClubCancel", ""), ("ClubHelp","05-after-cancel"), ("ClubDone","")
            };
            if (half) menu.Add(("ClubLength", ""));
            // Verify the restored random slot before explicitly choosing a duplicate octopus.
            if (role == "octopus")
            {
                menu.Add(("ClubSeat2", "05-chosen"));
                menu.Add(("ClubPick-octopus", ""));
                menu.Add(("ClubBegin", "05-duplicate"));
            }
            else menu.Add(("ClubBegin", "05-chosen"));
            menu.Add(("ClubTarget0","06-opening"));
            menu.Add(("ClubTarget5","06-first"));
            menu.Add(("ClubEye","06-other"));
            menu.Add(("ClubHelp","06-combined"));
            menu.Add(("ClubDone",""));
            menu.Add(("ClubTarget5","06-restored"));
            menu.Add(("ClubEye","06-eye-only"));
            menu.Add((role=="owl" ? "ClubEye" : "ClubSkip", "06-cleared"));
            if (role=="owl") menu.Add(("ClubConfirm", "07-eye"));
            GameObject? stableControl=null;
            foreach (var step in menu)
            {
                yield return null;
                yield return null;
                yield return new WaitForEndOfFrame();
                if (GameObject.Find("ClubAI") != null || GameObject.Find("ClubSeat0") != null ||
                    GameObject.Find("ClubPrev") != null || GameObject.Find("ClubNext") != null)
                { Fail("unexpected cheat toggle or hero switch"); yield break; }
                if (step.shot=="05-room" || step.shot=="05-chosen" || step.shot=="05-duplicate")
                {
                    for (int seat=1;seat<4;seat++)
                    {
                        bool random = GameObject.Find("ClubRandom"+seat)!=null;
                        if (random != (step.shot=="05-room" || (step.shot=="05-chosen" && seat==2)))
                        { Fail("random seat "+seat); yield break; }
                    }
                }
                if (step.shot.Length>0)
                {
                    if (step.shot=="01-home" || step.shot=="04-menu") stableControl=GameObject.Find("ClubSolo");
                    if (step.shot=="02-roles") stableControl=GameObject.Find("ClubRole-"+role);
                    if (step.shot=="05-room") stableControl=GameObject.Find("ClubSeat1");
                    if (step.shot=="06-opening") stableControl=GameObject.Find("ClubEye");
                    if (stableControl==null || !stableControl.activeInHierarchy)
                    { Fail("page rebuilt "+step.shot); yield break; }
                    if (step.shot=="01-auto" || step.shot=="01-paused")
                    {
                        string mode=step.shot=="01-auto"?"自动开始":"默认暂停";
                        if (GameObject.Find("ClubTimerMode")?.GetComponent<Text>()?.text!=mode)
                        { Fail("timer mode "+step.shot); yield break; }
                    }
                    if (step.shot.StartsWith("06-",StringComparison.Ordinal))
                    {
                        int cost=step.shot switch
                        {
                            "06-first" or "06-other" => 30,
                            "06-combined" or "06-restored" => 40,
                            "06-eye-only" => 10,
                            _ => 0
                        };
                        if (GameObject.Find("ClubSpent")?.GetComponent<Text>()?.text!=cost.ToString() ||
                            GameObject.Find("ClubBalance")?.GetComponent<Text>()?.text!=((half?100:50)-cost).ToString())
                        { Fail("opening points "+step.shot); yield break; }
                    }
                    CaptureFrame(Path.Combine(directory,step.shot+".png"));
                }
                if (step.shot=="01-settings" || step.shot=="05-chosen")
                {
                    var toggle=GameObject.Find("ClubLength");
                    var caption=GameObject.Find("ClubLengthName")?.GetComponent<Text>();
                    var points=GameObject.Find("ClubLengthPoints")?.GetComponent<Text>();
                    bool expectHalf=step.shot=="05-chosen" && half;
                    for (int pass=0; pass<2; pass++)
                    {
                        if (!TryRaycastAndClick(toggle,out error)) { Fail("toggle "+error); yield break; }
                        expectHalf=!expectHalf;
                        for (int frame=0;frame<3;frame++)
                        {
                            yield return null;
                            yield return new WaitForEndOfFrame();
                            if (toggle==null || toggle!=GameObject.Find("ClubLength") ||
                                caption==null || caption.text!=(expectHalf?"半庄":"1/4 庄") ||
                                points==null || points.text!=(expectHalf?"100":"50"))
                            { Fail("unstable match length "+step.shot); yield break; }
                            if (role=="owl")
                                CaptureFrame(Path.Combine(directory,$"{step.shot}-{pass}-{frame}.png"));
                        }
                    }
                }
                if (!TryRaycastAndClick(GameObject.Find(step.button),out error))
                { Fail(step.button+": "+error);yield break; }
            }
            if (ClubMenu.Characters[ClubMenu.CharacterAt(0)]!=role ||
                ClubMenu.CharacterAt(1)!=1 || ClubMenu.CharacterAt(3)!=2 ||
                (uint)ClubMenu.CharacterAt(2)>=ClubMenu.Characters.Length ||
                (ClubMenu.OpponentMask("snail") & 2)==0 || (ClubMenu.OpponentMask("skunk") & 8)==0)
            { Fail("resolved seats"); yield break; }
            float stop = Time.realtimeSinceStartup+60f;
            TablePresenter? table=null;
            while(Time.realtimeSinceStartup<stop)
            {
                table=UnityEngine.Object.FindFirstObjectByType<TablePresenter>();
                if(table!=null && table.LatestView?.Own?.Cheat?.TileMark != null && table.IsV3TableActive &&
                    table.V3TableView?.Graphic != null && table.V3TableView.Graphic.RenderOwnHand &&
                    table.V3TableView.Graphic.mainTexture!=Texture2D.whiteTexture &&
                    GameObject.Find("TileMarkButton")?.GetComponent<Button>()?.interactable==true &&
                    table.V3TableView.GetOwnSlotObject(0)?.GetComponent<Button>()?.interactable==true)break;
                yield return null;
            }
            yield return new WaitForEndOfFrame();
            CaptureFrame(Path.Combine(directory,"08-table.png"));
            var seats = (AppRoot.Instance?.Composition.ChannelFactory as LocalTableChannelFactory)?.ActiveMatchCharacters;
            if (seats == null || (role == "octopus" && seats.ForSeat(2) != "octopus"))
            { Fail("missing match roster or computer octopus"); yield break; }
            for (int seat = 0; seat < 4; seat++)
            {
                if (seats.ForSeat(seat) != ClubMenu.Characters[ClubMenu.CharacterAt(seat)])
                { Fail("match roster differs from selection"); yield break; }
            }
            var cheat=table?.LatestView?.Own?.Cheat;
            int required=role=="snail"?4:3;
            long initial=half?100:50;
            if (role=="owl" && cheat!=null)
            {
                // Look-through costs 10. Cancelling a computer's opening plan earns 10 each.
                if (cheat.Ledger.Count<1 || cheat.Ledger[0].ReasonCode!="KANCHUAN" ||
                    cheat.Ledger[0].Amount!=-10 || cheat.Ledger[0].BalanceAfter!=initial-10)
                { Fail("owl opening charge"); yield break; }
                initial-=10;
                if (cheat.Ledger.Count>1)
                {
                    var award=cheat.Ledger[1];
                    if (cheat.Ledger.Count!=2 || award.ReasonCode!="OWL_SHUFFLE" ||
                        award.Amount<10 || award.Amount>30 || award.Amount%10!=0)
                    { Fail("owl opening reward"); yield break; }
                    initial+=award.Amount;
                }
            }
            if(Time.realtimeSinceStartup>=stop || table==null || cheat?.TileMark==null ||
               cheat.TileMark.RequiredTiles!=required || cheat.TileMark.IsSkunk!=(role=="skunk") ||
               LocalLiteRunContext.CurrentCharacterId!=role || cheat.CheatPoints!=initial)
            {Fail("TABLE "+role+" required="+cheat?.TileMark?.RequiredTiles+" points="+cheat?.CheatPoints);yield break;}
            if(!TryRaycastAndClick(GameObject.Find("TileMarkButton"),out error))
            {Fail("mark "+error);yield break;}
            yield return null;
            for(int i=0;i<required;i++)
            {
                if(!TryRaycastAndClick(table.V3TableView!.GetOwnSlotObject(i)!,out error))
                {Fail("slot "+i+" "+error);yield break;}
                yield return null;
            }
            yield return new WaitForEndOfFrame();
            CaptureFrame(Path.Combine(directory,"09-selection.png"));
            if(!TryRaycastAndClick(GameObject.Find("ConfirmTileMarkButton"),out error))
            {Fail("submit "+error);yield break;}
            stop=Time.realtimeSinceStartup+8f;
            while(Time.realtimeSinceStartup<stop && table.LatestView?.Own?.Cheat?.TileMark?.Groups.Count!=1) yield return null;
            yield return new WaitForSecondsRealtime(.65f);
            yield return new WaitForEndOfFrame();
            CaptureFrame(Path.Combine(directory,"10-marked.png"));
            cheat=table.LatestView?.Own?.Cheat;
            if(cheat?.TileMark==null || cheat.TileMark.Groups.Count!=1 || cheat.TileMark.Groups[0].Tiles.Count!=required ||
               cheat.CheatPoints!=initial-10 || table.V3TableView?.CurrentState?.MarkRounds.Count!=required)
            {Fail("result points="+cheat?.CheatPoints+" marks="+cheat?.TileMark?.Groups.Count);yield break;}
            foreach(var tile in cheat.TileMark.Groups[0].Tiles)
            {
                int? rounds=tile.FutureRoundsRemaining;
                if(rounds!=2 && !(role=="skunk" && rounds==3)){Fail("duration "+rounds);yield break;}
                Debug.Log("CLUB_MARK rounds="+rounds);
            }
            var v3 = table.V3TableView!;
            var entry = v3.transform.Find("V3WallToggle")?.gameObject;
            if (entry == null || !TryRaycastAndClick(entry, out error))
            { Fail("wall toggle " + error); yield break; }
            yield return new WaitForSecondsRealtime(.24f);
            yield return new WaitForEndOfFrame();
            CaptureFrame(Path.Combine(directory, "11-wall.png"));
            string[] labels = { "下家（南）", "对家（西）", "上家（北）", "本家（东）" };
            for (int row = 0; row < labels.Length; row++)
            {
                string label = v3.VisibleWallRowLabel(row);
                if (label != labels[row]) { Fail("wall row " + row + " " + label); yield break; }
                Debug.Log("CLUB_WALL " + row + " " + label);
            }
            Debug.Log("CLUB_SMOKE_PASS role="+role+" count="+required+" points="+cheat.CheatPoints);
            Application.Quit(0);
        }

        private IEnumerator RunLocalLiteV3RoundSmokeSequence(string evidenceDir)
        {
            Directory.CreateDirectory(evidenceDir);
            var result = new V3RoundSmokeResult();
            var shots = new List<string>();
            AppRoot? app = AppRoot.Instance;
            LocalTableChannelFactory? factory = app?.Composition.ChannelFactory as LocalTableChannelFactory;
            string failure = app == null || factory == null || !app.Composition.Config.localLiteMode
                ? "LITE_V3_ROUND_CONTEXT_UNAVAILABLE"
                : string.Empty;

            if (failure.Length == 0)
            {
                float menuDeadline = Time.realtimeSinceStartup + 20f;
                while (app!.Router.CurrentScene != SceneId.Menu && Time.realtimeSinceStartup < menuDeadline)
                    yield return null;
                yield return null;
                Canvas.ForceUpdateCanvases();

                GameObject? playBtn = GameObject.Find("PlayButton");
                if (playBtn == null || !TryRaycastAndClick(playBtn, out failure))
                {
                    if (failure.Length == 0) failure = "MENU_PLAY_BUTTON_MISSING";
                }
                else
                {
                var r1ConfirmErr = new string[1];
                yield return WaitAndClickOpeningConfirm(1, r1ConfirmErr);
                if (r1ConfirmErr[0].Length > 0)
                {
                    failure = r1ConfirmErr[0];
                }
                }
            }

            TablePresenter? presenter = null;
            V3TableView? v3 = null;
            if (failure.Length == 0)
            {
                float tableDeadline = Time.realtimeSinceStartup + 60f;
                while (Time.realtimeSinceStartup < tableDeadline)
                {
                    if (app!.Router.CurrentScene == SceneId.Table)
                    {
                        presenter = UnityEngine.Object.FindFirstObjectByType<TablePresenter>();
                        if (presenter != null && presenter.LatestView?.Own != null && presenter.LatestView.Board.HasData)
                            break;
                    }
                    yield return null;
                }
                yield return null;
                Canvas.ForceUpdateCanvases();
                v3 = presenter?.V3TableView;
                if (presenter == null || !presenter.IsV3TableActive || v3 == null || v3.Graphic == null ||
                    !v3.Graphic.RenderOwnHand || v3.Graphic.mainTexture == Texture2D.whiteTexture ||
                    (GameObject.Find("OwnHandPanel")?.activeInHierarchy ?? false))
                {
                    failure = "V3_TABLE_INIT_CHECK_FAILED";
                }
                else
                {
                    result.roundId = presenter.LatestView!.Identity.RoundId;
                    yield return new WaitForEndOfFrame();
                    string shot1 = Path.Combine(evidenceDir, "01-v3-table-dealt.png");
                    CaptureFrame(shot1);
                    shots.Add(shot1);
                }
            }

            if (failure.Length == 0 && presenter != null && v3 != null)
            {
                SessionCoordinator? coordinator = app!.Composition.SessionCoordinator;
                if (coordinator == null)
                {
                    failure = "SESSION_COORDINATOR_MISSING";
                }
                else
                {
                    var smokeProjectionMapper = new PlayerTableProjectionMapper(new SystemTableClientClock());
                    var reconciler = new V3RoundActionReconciler();
                    var confirmedActions = new List<string>();
                    void OnSmokeReceipt(object? sender, TableReceiptResolvedEventArgs e)
                    {
                        reconciler.RecordReceipt(e);
                    }
                    void OnSmokeSessionChanged(object? sender, SessionViewState s)
                    {
                        PlayerTableViewState? projected = s.PlayerSnapshot != null ? smokeProjectionMapper.Project(s) : null;
                        reconciler.RecordPublication(s, projected);
                    }

                    coordinator.ReceiptResolved += OnSmokeReceipt;
                    coordinator.Changed += OnSmokeSessionChanged;
                    if (coordinator.Current != null)
                    {
                        OnSmokeSessionChanged(this, coordinator.Current);
                    }

                try
                {
                    float roundDeadline = Time.realtimeSinceStartup + 240f;
                    string lastConfirmedDecisionId = string.Empty;
                    bool firstInteractionDone = false;
                    bool midShotCaptured = false;
                    int ownSeat = PlayerTableV3Mapper.ResolveOwnSeat(presenter.LatestView!);

                    while (Time.realtimeSinceStartup < roundDeadline)
                    {
                        PlayerTableViewState? view = presenter.LatestView;
                        if (view != null && (view.Board.Phase == PlayerGamePhase.RoundEnd || view.Board.Phase == PlayerGamePhase.MatchEnd))
                        {
                            result.roundEndObserved = true;
                            result.finalPhase = view.Board.Phase.ToString();
                            break;
                        }

                        if (app.Router.CurrentScene == SceneId.Settlement)
                        {
                            result.settlementOpened = true;
                            if (view != null)
                            {
                                result.finalPhase = view.Board.Phase.ToString();
                                result.roundEndObserved = view.Board.Phase == PlayerGamePhase.RoundEnd || view.Board.Phase == PlayerGamePhase.MatchEnd;
                            }
                            break;
                        }

                        PlayerDecisionState? decision = view?.Own?.Decision;
                        if (decision == null ||
                            string.Equals(decision.DecisionId, lastConfirmedDecisionId, StringComparison.Ordinal) ||
                            presenter.InteractionState.Pending != null)
                        {
                            yield return null;
                            continue;
                        }

                        if (view!.Own!.Control != null && view.Own.Control.ControlledByComputer)
                        {
                            failure = "AUTO_CONTROL_TAKEOVER_WITHOUT_HUMAN_CONFIRM";
                            break;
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

                        // Capture a mid-round screenshot once enough discards exist on the table.
                        if (!midShotCaptured && view != null)
                        {
                            int maxRiver = 0;
                            foreach (var s in view.Seats)
                                if (s.Discards.Count > maxRiver) maxRiver = s.Discards.Count;
                            if (maxRiver >= 7)
                            {
                                yield return new WaitForEndOfFrame();
                                string midShot = Path.Combine(evidenceDir, "03-v3-midround.png");
                                CaptureFrame(midShot);
                                shots.Add(midShot);
                                midShotCaptured = true;
                            }
                        }

                        GameObject? tsumoGo = GameObject.Find("TsumoButton");
                        GameObject? ronGo = GameObject.Find("RonButton");
                        GameObject? passGo = GameObject.Find("PassButton");
                        GameObject? discardBtnGo = GameObject.Find("DiscardButton");

                        bool hasDraw = false;
                        var discardable = new HashSet<uint>();
                        for (int i = 0; i < decision.Candidates.Count; i++)
                        {
                            var cand = decision.Candidates[i];
                            if (cand.Action == PlayerActionKind.DrawTile) hasDraw = true;
                            else if (cand.Action == PlayerActionKind.DiscardTile && cand.TileIds.Count > 0) discardable.Add(cand.TileIds[0]);
                        }

                        if (tsumoGo != null && tsumoGo.activeInHierarchy && tsumoGo.GetComponent<Button>()?.interactable == true)
                        {
                            if (!TryRaycastAndClick(tsumoGo, out failure)) break;
                            if (!reconciler.TryBeginAttempt(presenter, view, PlayerActionKind.DeclareTsumo, null, null, out var tsumoAttempt, out failure)) break;
                            float w = Time.realtimeSinceStartup + 10f;
                            V3ReconciledActionEvidence? tsumoEvidence = null;
                            string? tsumoFail = null;
                            while (Time.realtimeSinceStartup < w)
                            {
                                if (reconciler.TryReconcile(tsumoAttempt!, presenter.LatestView, out tsumoEvidence, out tsumoFail) && presenter.InteractionState.Pending == null)
                                    break;
                                if (!string.IsNullOrEmpty(tsumoFail)) break;
                                yield return null;
                            }
                            if (tsumoEvidence == null || !string.IsNullOrEmpty(tsumoFail))
                            {
                                failure = $"TSUMO_NOT_RECONCILED:{tsumoFail ?? "TIMEOUT"}";
                                break;
                            }
                            lastConfirmedDecisionId = decision.DecisionId;
                            confirmedActions.Add($"TSUMO:{decision.DecisionId}:req={tsumoAttempt!.ExpectedRequestId}:scope={tsumoAttempt.ExpectedScopeId}:cmdVer={tsumoEvidence.CommandVersion}:eventSeq={tsumoEvidence.EventSeq}:{tsumoEvidence.PublicProof}");
                            yield return null;
                            continue;
                        }

                        if (ronGo != null && ronGo.activeInHierarchy && ronGo.GetComponent<Button>()?.interactable == true)
                        {
                            if (!TryRaycastAndClick(ronGo, out failure)) break;
                            if (!reconciler.TryBeginAttempt(presenter, view, PlayerActionKind.DeclareRon, null, null, out var ronAttempt, out failure)) break;
                            float w = Time.realtimeSinceStartup + 10f;
                            V3ReconciledActionEvidence? ronEvidence = null;
                            string? ronFail = null;
                            while (Time.realtimeSinceStartup < w)
                            {
                                if (reconciler.TryReconcile(ronAttempt!, presenter.LatestView, out ronEvidence, out ronFail) && presenter.InteractionState.Pending == null)
                                    break;
                                if (!string.IsNullOrEmpty(ronFail)) break;
                                yield return null;
                            }
                            if (ronEvidence == null || !string.IsNullOrEmpty(ronFail))
                            {
                                failure = $"RON_NOT_RECONCILED:{ronFail ?? "TIMEOUT"}";
                                break;
                            }
                            lastConfirmedDecisionId = decision.DecisionId;
                            confirmedActions.Add($"RON:{decision.DecisionId}:req={ronAttempt!.ExpectedRequestId}:scope={ronAttempt.ExpectedScopeId}:cmdVer={ronEvidence.CommandVersion}:eventSeq={ronEvidence.EventSeq}:{ronEvidence.PublicProof}");
                            yield return null;
                            continue;
                        }

                        if (hasDraw && discardBtnGo != null && discardBtnGo.activeInHierarchy && discardBtnGo.GetComponent<Button>()?.interactable == true)
                        {
                            if (!TryRaycastAndClick(discardBtnGo, out failure)) break;
                            if (!reconciler.TryBeginAttempt(presenter, view, PlayerActionKind.DrawTile, null, null, out var drawAttempt, out failure)) break;
                            float w = Time.realtimeSinceStartup + 10f;
                            V3ReconciledActionEvidence? drawEvidence = null;
                            string? drawFail = null;
                            while (Time.realtimeSinceStartup < w)
                            {
                                if (reconciler.TryReconcile(drawAttempt!, presenter.LatestView, out drawEvidence, out drawFail) && presenter.InteractionState.Pending == null)
                                    break;
                                if (!string.IsNullOrEmpty(drawFail)) break;
                                yield return null;
                            }
                            if (drawEvidence == null || !string.IsNullOrEmpty(drawFail))
                            {
                                failure = $"DRAW_CONFIRM_NOT_RECONCILED:{drawFail ?? "TIMEOUT"}";
                                break;
                            }
                            result.drawConfirmations++;
                            lastConfirmedDecisionId = decision.DecisionId;
                            confirmedActions.Add($"DRAW:{decision.DecisionId}:req={drawAttempt!.ExpectedRequestId}:scope={drawAttempt.ExpectedScopeId}:cmdVer={drawEvidence.CommandVersion}:eventSeq={drawEvidence.EventSeq}:{drawEvidence.PublicProof}");
                            yield return null;
                            continue;
                        }

                        if (discardable.Count > 0 && view?.Own != null)
                        {
                            var closedField = typeof(TablePresenter).GetField("_displayedClosedTiles",
                                System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic);
                            var displayed = closedField?.GetValue(presenter) as List<uint>;

                            if (!firstInteractionDone && displayed != null && displayed.Count > 0)
                            {
                                GameObject? sortGo = GameObject.Find("LocalLiteHandSortButton");
                                if (sortGo != null && sortGo.activeInHierarchy)
                                {
                                    var beforeSort = new List<uint>(displayed);
                                    bool wasSorted = presenter.IsHandSortEnabled;
                                    if (!TryRaycastAndClick(sortGo, out failure)) break;
                                    yield return null;
                                    if (presenter.IsHandSortEnabled == wasSorted)
                                    {
                                        failure = "SORT_TOGGLE_FIRST_CLICK_NO_EFFECT";
                                        break;
                                    }
                                    bool sortValid = displayed.Count == view.Own.ClosedTiles.Count;
                                    if (sortValid && !presenter.IsHandSortEnabled)
                                    {
                                        for (int si = 0; si < displayed.Count; si++)
                                        {
                                            if (displayed[si] != view.Own.ClosedTiles[si]) { sortValid = false; break; }
                                        }
                                    }
                                    else if (sortValid)
                                    {
                                        for (int si = 1; si < displayed.Count; si++)
                                        {
                                            if (displayed[si] < displayed[si - 1]) { sortValid = false; break; }
                                        }
                                    }
                                    if (!sortValid)
                                    {
                                        failure = "SORT_TOGGLE_DISPLAYED_ORDER_MISMATCH";
                                        break;
                                    }
                                    if (!TryRaycastAndClick(sortGo, out failure)) break;
                                    yield return null;
                                    if (presenter.IsHandSortEnabled != wasSorted)
                                    {
                                        failure = "SORT_TOGGLE_RESTORE_NO_EFFECT";
                                        break;
                                    }
                                    result.sortToggleTested = true;
                                }

                                GameObject? toggleGo = presenter.UiModeToggleButton?.gameObject;
                                if (toggleGo != null && toggleGo.activeInHierarchy)
                                {
                                    if (!TryRaycastAndClick(toggleGo, out failure)) break;
                                    yield return null;
                                    Canvas.ForceUpdateCanvases();
                                    if (presenter.IsV3TableActive || !(GameObject.Find("OwnHandPanel")?.activeInHierarchy ?? false))
                                    {
                                        failure = "V3_FALLBACK_TO_LEGACY_FAILED";
                                        break;
                                    }
                                    if (!TryRaycastAndClick(toggleGo, out failure)) break;
                                    yield return null;
                                    Canvas.ForceUpdateCanvases();
                                    if (!presenter.IsV3TableActive || (GameObject.Find("OwnHandPanel")?.activeInHierarchy ?? false) || v3.ActiveOwnSlotCount == 0)
                                    {
                                        failure = "V3_RESTORE_FROM_LEGACY_FAILED";
                                        break;
                                    }
                                    result.fallbackTested = true;
                                }
                            }

                            int chosenSlot = -1;
                            bool chosenTsumogiri = false;
                            // Alternate between tedashi and tsumogiri (guaranteeing at least 1 of each).
                            if (result.discardsSubmitted % 2 == 1 && view.Own.DrawnTileId.HasValue && discardable.Contains(view.Own.DrawnTileId.Value))
                            {
                                chosenSlot = displayed != null ? displayed.Count : -1;
                                chosenTsumogiri = true;
                            }
                            if (chosenSlot < 0 && displayed != null)
                            {
                                for (int i = 0; i < displayed.Count; i++)
                                {
                                    if (discardable.Contains(displayed[i])) { chosenSlot = i; break; }
                                }
                            }
                            if (chosenSlot < 0 && view.Own.DrawnTileId.HasValue && discardable.Contains(view.Own.DrawnTileId.Value))
                            {
                                chosenSlot = displayed != null ? displayed.Count : -1;
                                chosenTsumogiri = true;
                            }

                            GameObject? slotGo = v3.GetOwnSlotObject(chosenSlot);
                            if (chosenSlot < 0 || slotGo == null)
                            {
                                failure = "V3_SLOT_NOT_FOUND_FOR_DISCARD";
                                break;
                            }

                            uint expectedTileId = chosenTsumogiri
                                ? view.Own.DrawnTileId!.Value
                                : displayed![chosenSlot];
                            int preDiscardCount = view.Seat(ownSeat)?.Discards.Count ?? 0;

                            if (!TryRaycastAndClick(slotGo, out failure)) break;
                            yield return null;
                            if (!presenter.InteractionState.Selection.HasSelection ||
                                v3.CurrentState?.Selected != chosenSlot ||
                                presenter.InteractionState.Selection.Action?.TileIds.Count == 0 ||
                                presenter.InteractionState.Selection.Action!.TileIds[0] != expectedTileId)
                            {
                                failure = $"V3_FIRST_CLICK_SELECTION_FAILED:slot={chosenSlot}:tile={expectedTileId}:sel={v3.CurrentState?.Selected}";
                                break;
                            }

                            if (!firstInteractionDone)
                            {
                                yield return new WaitForEndOfFrame();
                                string selShot = Path.Combine(evidenceDir, "02-v3-tile-selected.png");
                                CaptureFrame(selShot);
                                shots.Add(selShot);

                                GameObject? cancelGo = GameObject.Find("CancelSelectionButton");
                                if (cancelGo == null || !TryRaycastAndClick(cancelGo, out failure))
                                {
                                    if (failure.Length == 0) failure = "CANCEL_SELECTION_FAILED";
                                    break;
                                }
                                yield return null;
                                if (presenter.InteractionState.Selection.HasSelection || v3.CurrentState?.Selected != -1)
                                {
                                    failure = "V3_CANCEL_SELECTION_FAILED";
                                    break;
                                }
                                result.cancelSelectionTested = true;
                                firstInteractionDone = true;

                                if (!TryRaycastAndClick(slotGo, out failure)) break;
                            }

                            // Second click within 0.38s double-click window commits discard.
                            if (!TryRaycastAndClick(slotGo, out failure)) break;
                            if (!reconciler.TryBeginAttempt(presenter, view, PlayerActionKind.DiscardTile, expectedTileId, chosenTsumogiri, out var discardAttempt, out failure)) break;

                            // Reconcile strictly via exact (ScopeId, RequestId) Applied receipt + same-round TileDiscarded event + river/claim proof.
                            float reconcileDeadline = Time.realtimeSinceStartup + 12f;
                            V3ReconciledActionEvidence? discardEvidence = null;
                            string? discardFail = null;
                            while (Time.realtimeSinceStartup < reconcileDeadline)
                            {
                                if (reconciler.TryReconcile(discardAttempt!, presenter.LatestView, out discardEvidence, out discardFail) && presenter.InteractionState.Pending == null)
                                    break;
                                if (!string.IsNullOrEmpty(discardFail)) break;
                                yield return null;
                            }

                            if (discardEvidence == null || !string.IsNullOrEmpty(discardFail))
                            {
                                failure = $"V3_DISCARD_NOT_RECONCILED:tile={expectedTileId}:tsumogiri={chosenTsumogiri}:req={discardAttempt!.ExpectedRequestId}:scope={discardAttempt.ExpectedScopeId}:{discardFail ?? "TIMEOUT"}";
                                break;
                            }

                            result.discardsSubmitted++;
                            if (chosenTsumogiri) result.tsumogiriCount++;
                            else result.tedashiCount++;
                            lastConfirmedDecisionId = decision.DecisionId;
                            confirmedActions.Add($"DISCARD:{(chosenTsumogiri ? "tsumogiri" : "tedashi")}:tile={expectedTileId}:dec={decision.DecisionId}:req={discardAttempt!.ExpectedRequestId}:scope={discardAttempt.ExpectedScopeId}:cmdVer={discardEvidence.CommandVersion}:eventSeq={discardEvidence.EventSeq}:{discardEvidence.PublicProof}");
                            yield return null;
                            continue;
                        }

                        if (passGo != null && passGo.activeInHierarchy && passGo.GetComponent<Button>()?.interactable == true)
                        {
                            if (!TryRaycastAndClick(passGo, out failure)) break;
                            if (!reconciler.TryBeginAttempt(presenter, view, PlayerActionKind.Pass, null, null, out var passAttempt, out failure)) break;
                            float w = Time.realtimeSinceStartup + 10f;
                            V3ReconciledActionEvidence? passEvidence = null;
                            string? passFail = null;
                            while (Time.realtimeSinceStartup < w)
                            {
                                if (reconciler.TryReconcile(passAttempt!, presenter.LatestView, out passEvidence, out passFail) && presenter.InteractionState.Pending == null)
                                    break;
                                if (!string.IsNullOrEmpty(passFail)) break;
                                yield return null;
                            }
                            if (passEvidence == null || !string.IsNullOrEmpty(passFail))
                            {
                                failure = $"PASS_NOT_RECONCILED:{passFail ?? "TIMEOUT"}";
                                break;
                            }
                            result.passesSubmitted++;
                            lastConfirmedDecisionId = decision.DecisionId;
                            confirmedActions.Add($"PASS:{decision.DecisionId}:req={passAttempt!.ExpectedRequestId}:scope={passAttempt.ExpectedScopeId}:cmdVer={passEvidence.CommandVersion}:eventSeq={passEvidence.EventSeq}:{passEvidence.PublicProof}");
                            yield return null;
                            continue;
                        }

                        yield return null;
                    }
                }
                finally
                {
                    coordinator.ReceiptResolved -= OnSmokeReceipt;
                    coordinator.Changed -= OnSmokeSessionChanged;
                }

                result.confirmedActions = confirmedActions.ToArray();
                if (failure.Length == 0 && !result.roundEndObserved && app.Router.CurrentScene != SceneId.Settlement)
                {
                    result.finalPhase = presenter.LatestView?.Board.Phase.ToString() ?? "Unknown";
                    failure = $"ROUND_DID_NOT_FINISH:phase={result.finalPhase}:discards={result.discardsSubmitted}";
                }

                if (failure.Length == 0 && !result.settlementOpened)
                {
                    float settleDeadline = Time.realtimeSinceStartup + 20f;
                    while (app!.Router.CurrentScene != SceneId.Settlement && Time.realtimeSinceStartup < settleDeadline)
                        yield return null;
                    result.settlementOpened = app.Router.CurrentScene == SceneId.Settlement;
                }

                if (failure.Length == 0 && !result.settlementOpened)
                {
                    failure = "SETTLEMENT_NOT_OPENED";
                }
                else if (failure.Length == 0)
                {
                    SettlementPresenter? settle = UnityEngine.Object.FindFirstObjectByType<SettlementPresenter>();
                    if (settle == null)
                    {
                        failure = "SETTLEMENT_PRESENTER_MISSING";
                    }
                    else
                    {
                        SettlementViewModel settledModel = SettlementModelExtractor.Extract(app.Composition.SessionView?.Current);
                        result.settlementRoundId = settledModel.Round?.RoundId ?? string.Empty;
                        result.settlementRoundMatched = !string.IsNullOrEmpty(result.roundId) &&
                                                        string.Equals(result.settlementRoundId, result.roundId, StringComparison.Ordinal);
                        if (!result.settlementRoundMatched)
                        {
                            failure = $"SETTLEMENT_ROUND_MISMATCH:table={result.roundId}:settlement={result.settlementRoundId}";
                        }
                        else
                        {
                            yield return null;
                            yield return new WaitForEndOfFrame();
                            string settleShot = Path.Combine(evidenceDir, "04-settlement.png");
                            CaptureFrame(settleShot);
                            shots.Add(settleShot);
                        }
                    }
                }
            }

            if (failure.Length == 0 &&
                (result.discardsSubmitted < 2 ||
                 result.tsumogiriCount < 1 ||
                 result.tedashiCount < 1 ||
                 !result.sortToggleTested ||
                 !result.cancelSelectionTested ||
                 !result.fallbackTested ||
                 !result.roundEndObserved ||
                 !result.settlementOpened ||
                 !result.settlementRoundMatched))
            {
                failure = $"INCOMPLETE_V3_ROUND_EVIDENCE:discards={result.discardsSubmitted}:tsumogiri={result.tsumogiriCount}:tedashi={result.tedashiCount}:roundEnd={result.roundEndObserved}:matched={result.settlementRoundMatched}";
            }

            result.status = failure.Length == 0 ? "PASS" : "FAIL";
            result.failure = failure;
            result.screenshots = shots.ToArray();
            try
            {
                File.WriteAllText(Path.Combine(evidenceDir, "v3-round-smoke-result.json"),
                    JsonUtility.ToJson(result, true) + "\n");
            }
            catch { }

            if (app != null)
            {
                Task<ShutdownResult> shutdown = app.Composition.ShutdownAsync("V3_ROUND_SMOKE_DONE");
                float sdDeadline = Time.realtimeSinceStartup + 10f;
                while (!shutdown.IsCompleted && Time.realtimeSinceStartup < sdDeadline) yield return null;
            }
            if (result.status == "PASS")
                Debug.Log($"LOCAL_LITE_V3_ROUND_SMOKE_PASS discards={result.discardsSubmitted} tsumogiri={result.tsumogiriCount} tedashi={result.tedashiCount} settlement={result.settlementOpened}");
            else
                Debug.LogError("LOCAL_LITE_V3_ROUND_SMOKE_FAILED: " + failure);
            Application.Quit(result.status == "PASS" ? 0 : 1);
            }
        }
#endif

        private void CaptureFrame(string path)
        {
            int w = Mathf.Max(1, Screen.width);
            int h = Mathf.Max(1, Screen.height);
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

                if (i == 0)
                {
                    yield return null;
                    Canvas.ForceUpdateCanvases();
                    TablePresenter? presenter = UnityEngine.Object.FindFirstObjectByType<TablePresenter>();
                    V3TableResources themeResources = V3TableThemeLoader.Load();
                    V3TableView? v3View = presenter?.V3TableView;
                    if (presenter == null ||
                        !presenter.IsV3TableActive ||
                        v3View == null ||
                        v3View.FeltImage?.sprite == null ||
                        !themeResources.HasAllFaceSprites ||
                        v3View.Graphic == null ||
                        !v3View.Graphic.RenderOwnHand ||
                        v3View.Graphic.mainTexture == Texture2D.whiteTexture ||
                        string.IsNullOrEmpty(v3View.RoundLabelText) ||
                        v3View.RoundLabelText == "-")
                    {
                        failure = "LITE_V3_TABLE_VERIFY_FAILED";
                        break;
                    }
                    string roundText = v3View.RoundLabelText;
                    string texName = v3View.Graphic.mainTexture.name;
                    presenter.SetUseV3Table(false);
                    bool legacyWorked = !presenter.IsV3TableActive;
                    presenter.SetUseV3Table(true);
                    bool v3Restored = presenter.IsV3TableActive;
                    if (!legacyWorked || !v3Restored)
                    {
                        failure = "LITE_V3_TOGGLE_VERIFY_FAILED";
                        break;
                    }
                    Debug.Log($"PLAYER_V3_TABLE_VERIFIED round={roundText} faces=37 felt={v3View.FeltImage.sprite.name} tex={texName} toggle=ok");
                }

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
