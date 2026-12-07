#nullable enable
using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using NUnit.Framework;
using UnityEngine;
using UnityEngine.TestTools;
using Mahjong.Client;
using Mahjong.Contracts;
using Mahjong.Contracts.Wire;
using Mahjong.Unity.AiPreflight;
using Mahjong.Unity.App;
using Mahjong.Unity.Platform;
using Mahjong.Unity.Table;
using Mahjong.Unity.UI;

namespace Mahjong.Unity.Tests.PlayMode
{
    [TestFixture]
    public sealed class LocalLiteL1PlayModeTests
    {
        private readonly List<string> _tempRoots = new List<string>();
        private AppRoot? _activeApp;

        [TearDown]
        public void TearDown()
        {
            try
            {
                if (_activeApp != null)
                {
                    Task<ShutdownResult> shutdown = _activeApp.Composition.ShutdownAsync("PLAYMODE_TEARDOWN");
                    DateTime deadline = DateTime.UtcNow.AddSeconds(10);
                    while (!shutdown.IsCompleted && DateTime.UtcNow < deadline) Thread.Sleep(10);
                }
            }
            catch
            {
            }

            _activeApp = null;
            LocalLiteRunContext.ResetForTest();
            AppRoot existing = UnityEngine.Object.FindFirstObjectByType<AppRoot>();
            if (existing != null) UnityEngine.Object.DestroyImmediate(existing.gameObject);

            foreach (string root in _tempRoots)
            {
                try
                {
                    if (Directory.Exists(root)) Directory.Delete(root, true);
                }
                catch
                {
                }
            }
            _tempRoots.Clear();
        }

        [UnityTest]
        public IEnumerator LocalLiteDefault_RealRound_StaysBasicAndConservesTilesAndPoints()
        {
            AppConfig config = CreateLiteConfig(enableL1: false, modelDir: null, seed: 2026120601UL);
            LocalLiteL1RoomDiagnosticsSnapshot? diag = null;
            LocalLiteL1ConservationSnapshot? cons = null;
            yield return RunSingleRealLiteRound(config, r => diag = r.diag, c => cons = c);

            Assert.IsNotNull(diag);
            Assert.IsNotNull(cons);
            Assert.IsFalse(diag!.L1Enabled);
            Assert.IsFalse(diag.L1Loaded);
            Assert.AreEqual("DISABLED", diag.L1Status);
            Assert.AreEqual(4, diag.SeatBindings.Count);
            foreach (LocalLiteL1SeatBindingInfo b in diag.SeatBindings)
            {
                Assert.AreEqual("baseline-basic", b.EffectiveStrategyId);
                Assert.IsFalse(b.UsesModelInference);
                Assert.IsFalse(b.IsDegradedFallback);
                Assert.IsFalse(b.CheatsEnabled);
            }
            Assert.IsTrue(cons!.Passed, cons.Error);
            Assert.AreEqual(136, cons.WallAssignedCount);
            Assert.AreEqual(136, cons.RecoveryUniqueTileCount);
            Assert.AreEqual(100_000L, cons.TotalPointsWithRiichiSticks);
            Assert.AreEqual(0, cons.CheatUsageCount);
        }

        [UnityTest]
        public IEnumerator LocalLiteL1Enabled_MissingModel_DegradesToBasicAndConservesTilesAndPoints()
        {
            AppConfig config = CreateLiteConfig(
                enableL1: true,
                modelDir: "MissingLocalLiteL1ModelDir_" + Guid.NewGuid().ToString("N"),
                seed: 2026120602UL);
            LocalLiteL1RoomDiagnosticsSnapshot? diag = null;
            LocalLiteL1ConservationSnapshot? cons = null;
            yield return RunSingleRealLiteRound(config, r => diag = r.diag, c => cons = c);

            Assert.IsNotNull(diag);
            Assert.IsNotNull(cons);
            Assert.IsTrue(diag!.L1Enabled);
            Assert.IsFalse(diag.L1Loaded);
            Assert.AreEqual("DEGRADED_TO_BASIC", diag.L1Status);
            Assert.AreEqual("MANIFEST_MISSING", diag.L1FallbackReason);
            Assert.AreEqual(4, diag.SeatBindings.Count);
            foreach (LocalLiteL1SeatBindingInfo b in diag.SeatBindings)
            {
                Assert.AreEqual("model-inference", b.RequestedStrategyId);
                Assert.AreEqual("baseline-basic", b.EffectiveStrategyId);
                Assert.IsFalse(b.UsesModelInference);
                Assert.IsTrue(b.IsDegradedFallback);
                Assert.AreEqual("MANIFEST_MISSING", b.FallbackReason);
                Assert.IsFalse(b.CheatsEnabled);
            }
            Assert.IsTrue(cons!.Passed, cons.Error);
            Assert.AreEqual(136, cons.WallAssignedCount);
            Assert.AreEqual(136, cons.RecoveryUniqueTileCount);
            Assert.AreEqual(100_000L, cons.TotalPointsWithRiichiSticks);
            Assert.AreEqual(0, cons.CheatUsageCount);
        }

        [UnityTest]
        public IEnumerator LocalLite_SameSeedTwoRuns_AndPlayerSpectatorProjections_DoNotLeakSeed()
        {
            foreach (ulong seed in new ulong[] { 1UL, 2026120609UL })
            {
                string? room1 = null;
                string? round1 = null;
                string? scope1 = null;
                string? openTiles1 = null;
                int openDealer1 = -1;
                string? openDora1 = null;
                string? room2 = null;
                string? round2 = null;
                string? scope2 = null;
                string? openTiles2 = null;
                int openDealer2 = -1;
                string? openDora2 = null;

                for (int attempt = 0; attempt < 2; attempt++)
                {
                    LocalLiteRunContext.ResetForTest();
                    AppRoot existing = UnityEngine.Object.FindFirstObjectByType<AppRoot>();
                    if (existing != null) UnityEngine.Object.DestroyImmediate(existing.gameObject);

                    string dataRoot = Path.Combine(Path.GetTempPath(), "MJL1_Seed_" + Guid.NewGuid().ToString("N").Substring(0, 8));
                    Directory.CreateDirectory(dataRoot);
                    _tempRoots.Add(dataRoot);
                    AppConfig cfg = CreateLiteConfig(enableL1: false, modelDir: null, seed: seed);
                    cfg.localLiteDataRoot = dataRoot;
                    _activeApp = AppRoot.EnsureInitialized(cfg, null, dataRoot);
                    LocalTableChannelFactory factory = (LocalTableChannelFactory)_activeApp.Composition.ChannelFactory;

                    Task<bool> menu = _activeApp.Router.LoadAsync(SceneId.Menu);
                    yield return WaitUntil(() => menu.IsCompleted, 20f, "Menu load");
                    Assert.IsTrue(menu.Result);

                    Task<LocalGameStartResult> start = _activeApp.Router.StartLocalGameAsync(null, "player");
                    yield return WaitUntil(() => start.IsCompleted, 60f, "StartLocalGameAsync");
                    Assert.AreEqual(LocalGameStartStatus.Started, start.Result.Status);

                    yield return WaitUntil(
                        () => _activeApp.Composition.SessionCoordinator != null &&
                              _activeApp.Composition.SessionCoordinator.Current.State == TableConnectionState.Ready &&
                              _activeApp.Composition.SessionCoordinator.Current.PlayerSnapshot != null &&
                              _activeApp.Composition.SessionCoordinator.Current.Binding != null,
                        30f,
                        "Player session ready");

                    SessionCoordinator coord = _activeApp.Composition.SessionCoordinator!;
                    var mapper = new PlayerTableProjectionMapper(new SystemTableClientClock());
                    PlayerTableViewState openingView = mapper.Project(coord.Current);
                    string playerRoomId = factory.RoomId;
                    string playerRoundId = coord.Current.PlayerSnapshot!.RoundId;
                    string playerScopeId = coord.Current.Binding!.ScopeId;
                    string closedTilesStr = string.Join(",", openingView.Own!.ClosedTiles);
                    string doraStr = string.Join(",", openingView.Board.DoraIndicators);
                    AssertOpaqueIdentity(playerRoomId, playerRoundId, coord.Current.Binding.RoomId, coord.Current.Binding.TableId, playerScopeId);

                    if (attempt == 0)
                    {
                        room1 = playerRoomId;
                        round1 = playerRoundId;
                        scope1 = playerScopeId;
                        openTiles1 = closedTilesStr;
                        openDealer1 = openingView.Board.DealerSeat;
                        openDora1 = doraStr;

                        using var specCts = new CancellationTokenSource(TimeSpan.FromSeconds(15));
                        Task<ITableChannel> specTask = factory.CreateRoomViewerAsync(LocalRoomViewerRole.Spectator, -1, specCts.Token);
                        yield return WaitUntil(() => specTask.IsCompleted, 15f, "spectator channel");
                        ITableChannel specCh = specTask.Result;
                        var ticketSource = specCh as ILocalTableTicketSource
                            ?? throw new InvalidOperationException("Spectator channel did not expose a local ticket.");
                        var spectator = new TableSession(specCh, new InMemoryOutboxStore());
                        Task specOpen = spectator.OpenAsync(
                            new TableSessionOpenRequest(ticketSource.SessionTicket, LocalTableChannelFactory.ClientBuild),
                            specCts.Token);
                        yield return WaitUntil(() => specOpen.IsCompleted, 15f, "spectator open");
                        specOpen.GetAwaiter().GetResult();

                        DateTime specDeadline = DateTime.UtcNow.AddSeconds(15);
                        while ((spectator.State != TableConnectionState.Ready || spectator.Binding == null || spectator.PublicSnapshot == null) &&
                               DateTime.UtcNow < specDeadline)
                        {
                            Task pump = spectator.PumpOnceAsync(specCts.Token);
                            yield return WaitUntil(() => pump.IsCompleted, 10f, "spectator pump");
                            pump.GetAwaiter().GetResult();
                        }

                        Assert.AreEqual(TableConnectionState.Ready, spectator.State);
                        Assert.IsNotNull(spectator.Binding);
                        Assert.IsNotNull(spectator.PublicSnapshot);
                        Assert.IsNull(spectator.PlayerSnapshot, "Spectator must never receive PlayerSnapshot.");
                        string specWelcomeRoom = spectator.Binding!.RoomId.Value;
                        string specWelcomeTable = spectator.Binding.TableId;
                        string specSessionId = spectator.Binding.SessionId.Value;
                        string specRoundId = spectator.PublicSnapshot!.RoundId;
                        AssertOpaqueIdentity(specWelcomeRoom, specRoundId, specWelcomeTable, specSessionId);
                        Assert.AreEqual(playerRoomId, specWelcomeRoom);
                        Assert.AreEqual(playerRoundId, specRoundId);

                        Task specSessionClose = spectator.CloseAsync("SEED_CHECK", CancellationToken.None);
                        yield return WaitUntil(() => specSessionClose.IsCompleted, 10f, "spectator session close");
                        Task specClose = specCh.CloseAsync(new TableChannelCloseReason("SEED_CHECK", true), CancellationToken.None);
                        yield return WaitUntil(() => specClose.IsCompleted, 10f, "spectator close");
                    }
                    else
                    {
                        room2 = playerRoomId;
                        round2 = playerRoundId;
                        scope2 = playerScopeId;
                        openTiles2 = closedTilesStr;
                        openDealer2 = openingView.Board.DealerSeat;
                        openDora2 = doraStr;
                    }

                    Task<bool> close = _activeApp.Router.ReturnToMenuLiteAsync();
                    yield return WaitUntil(() => close.IsCompleted, 15f, "ReturnToMenuLiteAsync");
                    Assert.IsTrue(close.Result);
                    Task<ShutdownResult> shutdown = _activeApp.Composition.ShutdownAsync("SEED_CHECK");
                    yield return WaitUntil(() => shutdown.IsCompleted, 10f, "shutdown");
                    _activeApp = null;
                }

                Assert.AreNotEqual(room1, room2, $"RoomId must remain independent of seed={seed} across runs.");
                Assert.AreNotEqual(round1, round2, $"RoundId must remain independent of seed={seed} across runs.");
                Assert.AreNotEqual(scope1, scope2, $"ScopeId must remain independent of seed={seed} across runs.");
                Assert.AreEqual(openDealer1, openDealer2, $"Dealer must reproduce for seed={seed}.");
                Assert.AreEqual(openDora1, openDora2, $"Opening dora indicators must reproduce for seed={seed}.");
                Assert.AreEqual(openTiles1, openTiles2, $"Opening dealt tiles must reproduce for seed={seed}.");
            }
        }

        [UnityTest]
        public IEnumerator LocalLite_WithoutValidationMode_IgnoresSeedAndFaultInjection()
        {
            const ulong seed = 2026120609UL;
            string[] rooms = new string[2];

            for (int i = 0; i < 2; i++)
            {
                LocalLiteRunContext.ResetForTest();
                AppRoot existing = UnityEngine.Object.FindFirstObjectByType<AppRoot>();
                if (existing != null) UnityEngine.Object.DestroyImmediate(existing.gameObject);

                string dataRoot = Path.Combine(Path.GetTempPath(), "MJL1_NoVal_" + Guid.NewGuid().ToString("N").Substring(0, 8));
                Directory.CreateDirectory(dataRoot);
                _tempRoots.Add(dataRoot);
                var cfg = new AppConfig
                {
                    localLiteMode = true,
                    localLiteDataRoot = dataRoot,
                    localLiteValidationMode = false,
                    hasLocalLiteSeed = true,
                    localLiteSeed = seed,
                    localLiteL1InjectTimeoutCount = 2,
                    localLiteL1InjectTimeoutDelayMs = 80
                };
                _activeApp = AppRoot.EnsureInitialized(cfg, null, dataRoot);
                LocalTableChannelFactory factory = (LocalTableChannelFactory)_activeApp.Composition.ChannelFactory;

                Task<bool> menu = _activeApp.Router.LoadAsync(SceneId.Menu);
                yield return WaitUntil(() => menu.IsCompleted, 20f, "Menu load");
                Assert.IsTrue(menu.Result);

                Task<LocalGameStartResult> start = _activeApp.Router.StartLocalGameAsync(null, "player");
                yield return WaitUntil(() => start.IsCompleted, 60f, "StartLocalGameAsync");
                Assert.AreEqual(LocalGameStartStatus.Started, start.Result.Status);
                rooms[i] = factory.RoomId;
                AssertOpaqueIdentity(factory.RoomId);

                Task<bool> close = _activeApp.Router.ReturnToMenuLiteAsync();
                yield return WaitUntil(() => close.IsCompleted, 15f, "ReturnToMenuLiteAsync");
                Assert.IsTrue(close.Result);
                Task<ShutdownResult> shutdown = _activeApp.Composition.ShutdownAsync("NON_VALIDATION_CHECK");
                yield return WaitUntil(() => shutdown.IsCompleted, 10f, "shutdown");
                _activeApp = null;
            }

            Assert.AreNotEqual(rooms[0], rooms[1], "Without localLiteValidationMode, normal launches must remain non-deterministic even if seed is populated.");
        }

        [UnityTest]
        public IEnumerator LocalLite_CancelAfterLoadBeforePublish_DisposesCreatedSessionAndAllowsCleanReopen()
        {
            if (UnityEngine.Resources.Load("M205Preflight/model_manifest.v1") == null)
            {
                Assert.Inconclusive("M205Preflight fixture is absent.");
                yield break;
            }

            LocalLiteRunContext.ResetForTest();
            AppRoot existing = UnityEngine.Object.FindFirstObjectByType<AppRoot>();
            if (existing != null) UnityEngine.Object.DestroyImmediate(existing.gameObject);

            string dataRoot = Path.Combine(Path.GetTempPath(), "MJL1_Cancel_" + Guid.NewGuid().ToString("N").Substring(0, 8));
            Directory.CreateDirectory(dataRoot);
            _tempRoots.Add(dataRoot);
            string saRoot = Path.Combine(Path.GetTempPath(), "MJL1_CancelSA_" + Guid.NewGuid().ToString("N").Substring(0, 8));
            string saSub = Path.Combine(saRoot, "M205Preflight");
            Directory.CreateDirectory(saSub);
            _tempRoots.Add(saRoot);
            string srcOnnx = Path.GetFullPath(Path.Combine(UnityEngine.Application.dataPath, "Resources", "M205Preflight", "mahjong_preflight_v1.onnx"));
            byte[] onnxBytes = File.ReadAllBytes(srcOnnx);
            File.WriteAllBytes(Path.Combine(saSub, "mahjong_preflight_v1.onnx"), onnxBytes);
            string onnxSha;
            using (var sha = System.Security.Cryptography.SHA256.Create())
            {
                onnxSha = BitConverter.ToString(sha.ComputeHash(onnxBytes)).Replace("-", "").ToLowerInvariant();
            }
            File.WriteAllText(
                Path.Combine(saSub, "model_manifest.v1.json"),
                $@"{{
  ""schema_version"": ""ai-model-manifest-v1"",
  ""model_id"": ""mahjong-preflight-small-fp32-v1"",
  ""contract"": {{
    ""schema_version"": ""ai-tensor-contract-v1"",
    ""layout_version"": 1,
    ""feature_version"": 1,
    ""capability_contract_version"": 1,
    ""ruleset_version"": ""v5-riichi-standard-1"",
    ""ruleset_version_number"": 1,
    ""contract_manifest_sha256"": ""3b36bb2a5e12beb61893dab118855f0e7315f1d186739ef486516f4a7fdce0a1""
  }},
  ""onnx_artifact"": {{
    ""file"": ""mahjong_preflight_v1.onnx"",
    ""size_bytes"": {onnxBytes.Length},
    ""sha256"": ""{onnxSha}""
  }}
}}",
                new System.Text.UTF8Encoding(false));

            AppConfig cfg = CreateLiteConfig(enableL1: true, modelDir: "M205Preflight", seed: 2026120611UL);
            cfg.localLiteDataRoot = dataRoot;
            cfg.localLiteL1ModelDir = "M205Preflight";
            _activeApp = AppRoot.EnsureInitialized(cfg, null, dataRoot);
            LocalTableChannelFactory factory = (LocalTableChannelFactory)_activeApp.Composition.ChannelFactory;
            factory.L1StreamingAssetsRootOverrideForTest = saRoot;

            using var raceCts = new CancellationTokenSource();
            factory.OnAfterL1LoadedBeforePublishForTest = () => raceCts.Cancel();
            // Dispatch CreateAsync from Task.Run so LoadLocalLiteL1OnMainThreadAsync posts back to UnitySynchronizationContext.
            Task<ITableChannel> cancelledOpenTask = Task.Run(() => factory.CreateAsync(TableTransportKind.Local, raceCts.Token));
            yield return WaitUntil(() => cancelledOpenTask.IsCompleted, 30f, "cancelled CreateAsync completion");

            Assert.IsTrue(cancelledOpenTask.IsCanceled || cancelledOpenTask.IsFaulted, "CreateAsync canceled mid-load must not return a live channel.");
            Assert.IsFalse(factory.IsRoomOpen, "No room should remain open after cancellation.");
            Assert.AreEqual(1, factory.L1SessionCreateCountForTest, "Expected Sentis session creation to occur before cancellation.");
            Assert.AreEqual(1, factory.L1SessionDisposeCountForTest, "Created Sentis session must be disposed synchronously on main thread when canceled before publish.");

            // Clear hook and open a new room cleanly, then close and assert 2/2 disposed.
            factory.OnAfterL1LoadedBeforePublishForTest = null;
            Task<ITableChannel> reopenTask = factory.CreateAsync(TableTransportKind.Local, CancellationToken.None);
            yield return WaitUntil(() => reopenTask.IsCompleted, 30f, "reopen CreateAsync");
            ITableChannel ch = reopenTask.Result;
            Assert.IsTrue(factory.IsRoomOpen);
            Assert.AreEqual(2, factory.L1SessionCreateCountForTest);

            Task chClose = ch.CloseAsync(new TableChannelCloseReason("LOCAL_LEAVE", true), CancellationToken.None);
            yield return WaitUntil(() => chClose.IsCompleted, 10f, "channel close");
            Task roomClose = factory.CloseRoomAsync(CancellationToken.None);
            yield return WaitUntil(() => roomClose.IsCompleted, 15f, "room close");
            // Second idempotent close must not double-dispose or throw.
            Task secondClose = factory.CloseRoomAsync(CancellationToken.None);
            yield return WaitUntil(() => secondClose.IsCompleted, 10f, "idempotent second close");

            Assert.IsFalse(factory.IsRoomOpen);
            Assert.AreEqual(2, factory.L1SessionDisposeCountForTest);
            Assert.IsTrue(factory.GetActiveOrLastL1Diagnostics().SessionDisposed);
        }

        private static void AssertOpaqueIdentity(params string[] ids)
        {
            foreach (string id in ids)
            {
                if (string.IsNullOrEmpty(id)) continue;
                Assert.IsFalse(id.IndexOf("seeded-", StringComparison.OrdinalIgnoreCase) >= 0, $"Identifier '{id}' used legacy seeded- prefix.");
            }
        }

        private IEnumerator RunSingleRealLiteRound(
            AppConfig config,
            Action<(LocalLiteL1RoomDiagnosticsSnapshot diag, LocalLiteL1TimingSample[] timings)> onDiag,
            Action<LocalLiteL1ConservationSnapshot> onConservation)
        {
            LocalLiteRunContext.ResetForTest();
            AppRoot existing = UnityEngine.Object.FindFirstObjectByType<AppRoot>();
            if (existing != null) UnityEngine.Object.DestroyImmediate(existing.gameObject);

            string dataRoot = Path.Combine(Path.GetTempPath(), "Mahjong_L1_PlayMode_" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(dataRoot);
            _tempRoots.Add(dataRoot);
            config.localLiteDataRoot = dataRoot;

            _activeApp = AppRoot.EnsureInitialized(config, null, dataRoot);
            LocalTableChannelFactory? factory = _activeApp.Composition.ChannelFactory as LocalTableChannelFactory;
            Assert.IsNotNull(factory);

            Task<bool> menu = _activeApp.Router.LoadAsync(SceneId.Menu);
            yield return WaitUntil(() => menu.IsCompleted, 20f, "Menu load");
            Assert.IsTrue(menu.Result);

            Task<LocalGameStartResult> start = _activeApp.Router.StartLocalGameAsync(null, "player");
            yield return WaitUntil(() => start.IsCompleted, 60f, "StartLocalGameAsync");
            Assert.AreEqual(LocalGameStartStatus.Started, start.Result.Status);

            yield return WaitUntil(
                () => _activeApp.Composition.SessionCoordinator != null &&
                      _activeApp.Composition.SessionCoordinator.Current.State == TableConnectionState.Ready &&
                      _activeApp.Composition.SessionCoordinator.Current.PlayerSnapshot != null,
                30f,
                "Session ready");

            SessionCoordinator coordinator = _activeApp.Composition.SessionCoordinator!;
            var mapper = new PlayerTableProjectionMapper(new SystemTableClientClock());
            var intentFactory = new TableCommandIntentFactory(new SystemTableClientClock());
            string? lastDecisionKey = null;
            DateTime roundDeadline = DateTime.UtcNow.AddSeconds(120);

            while (DateTime.UtcNow < roundDeadline)
            {
                PlayerTableViewState view = mapper.Project(coordinator.Current);
                if (view.Board.Phase == PlayerGamePhase.RoundEnd)
                {
                    break;
                }

                if (view.Own?.Decision != null && view.Own.Decision.Candidates.Count > 0)
                {
                    string key = view.Identity.RoundId + "|" + view.Own.Decision.DecisionId + "|" + view.Identity.StateVersion;
                    if (!string.Equals(key, lastDecisionKey, StringComparison.Ordinal))
                    {
                        lastDecisionKey = key;
                        PlayerLegalActionState action = PickSafeAction(view.Own.Decision.Candidates);
                        var owner = new TableCommandOwnerContext(
                            new RequestId("pm-" + Guid.NewGuid().ToString("N")),
                            new RequestScopeId(view.Identity.ScopeId),
                            new StateVersion(view.Identity.StateVersion),
                            new OwnerEpoch(view.Identity.OwnerEpoch));
                        TableCommandIntent intent = intentFactory.CreateSubmitAction(view, action, owner);
                        ulong verBefore = coordinator.Current.PlayerSnapshot?.StateVersion ?? 0UL;
                        Task<CommandSubmission> submit = coordinator.SubmitAsync(intent.Command, CancellationToken.None);
                        yield return WaitUntil(() => submit.IsCompleted, 10f, "player submit");
                        Assert.IsTrue(submit.Result.Sent);
                        yield return WaitUntil(
                            () => mapper.Project(coordinator.Current).Board.Phase == PlayerGamePhase.RoundEnd ||
                                  (coordinator.Current.PlayerSnapshot?.StateVersion ?? 0UL) > verBefore,
                            15f,
                            "state version advance after player submit");
                        continue;
                    }
                }

                yield return null;
            }

            Assert.AreEqual(PlayerGamePhase.RoundEnd, mapper.Project(coordinator.Current).Board.Phase, "Round did not finish cleanly within 120s.");

            using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(10));
            Task<LocalLiteL1ConservationSnapshot> consTask = factory!.CaptureRoundConservationAsync(cts.Token);
            yield return WaitUntil(() => consTask.IsCompleted, 12f, "conservation capture");
            onConservation(consTask.Result);

            LocalLiteL1RoomDiagnosticsSnapshot openDiag = factory.GetActiveOrLastL1Diagnostics();
            LocalLiteL1TimingSample[] timings = factory.GetActiveOrLastL1TimingSamples();
            onDiag((openDiag, timings));

            Task<bool> close = _activeApp.Router.ReturnToMenuLiteAsync();
            yield return WaitUntil(() => close.IsCompleted, 15f, "ReturnToMenuLiteAsync");
            Assert.IsTrue(close.Result);
            Assert.IsFalse(factory.IsRoomOpen);
            Assert.IsNull(_activeApp.Composition.SessionCoordinator);
        }

        [UnityTest]
        [UnityPlatform(RuntimePlatform.WindowsEditor)]
        public IEnumerator OrtSession_MainThreadDisposeWithHungNativeRun_DoesNotBlockFramesAndReleasesOnce()
        {
            string onnxPath = Path.GetFullPath(Path.Combine(Application.dataPath, "Resources", "M205Preflight", "mahjong_preflight_v1.onnx"));
            Assert.IsTrue(File.Exists(onnxPath), "Missing M205Preflight onnx fixture: " + onnxPath);
            byte[] onnxBytes = File.ReadAllBytes(onnxPath);

            using var harness = new OrtModelInferenceSession.BlockedDisposeTestHarness(onnxBytes, "mahjong-preflight-v1");
            Assert.AreEqual("Succeeded", harness.WarmupStatus);
            harness.StartBlockedRun();
            yield return WaitUntil(() => harness.EnteredRun, 5f, "blocked ORT native Run entry");

            // Dispose directly on Unity main thread while native Run is still held.
            double disposeElapsedMs = harness.DisposeSessionOnCallerThread();
            Assert.Less(disposeElapsedMs, 100.0, $"Main-thread ORT Dispose blocked for {disposeElapsedMs:0.0} ms.");
            Assert.IsTrue(harness.IsSessionDisposed);
            Assert.IsFalse(harness.AreNativeResourcesDisposed);
            Assert.IsTrue(harness.CancelRequested);
            Assert.AreEqual(0, harness.ReleaseSessionCount);

            // Prove Unity frame loop advances cleanly on the main thread while native Run stays blocked.
            for (int i = 0; i < 4; i++)
            {
                yield return null;
                Assert.IsFalse(harness.BlockedRunTask!.IsCompleted);
                Assert.IsFalse(harness.AreNativeResourcesDisposed);
            }

            harness.ReleaseBlockedRun();
            yield return WaitUntil(() => harness.BlockedRunTask!.IsCompleted, 10f, "blocked ORT Run completion");
            Task<bool> drainTask = harness.WaitForNativeDrainAsync(TimeSpan.FromSeconds(5));
            yield return WaitUntil(() => drainTask.IsCompleted, 5f, "native drain completion");

            Assert.IsTrue(drainTask.Result);
            Assert.AreEqual("Cancelled", harness.BlockedRunStatus);
            Assert.IsTrue(harness.AreNativeResourcesDisposed);
            Assert.AreEqual(1, harness.ReleaseSessionCount);
            (string status, string reasonCode) = harness.RunPostDisposeProbe();
            Assert.AreEqual("Failed", status);
            Assert.AreEqual("SESSION_DISPOSED", reasonCode);
        }

        private static PlayerLegalActionState PickSafeAction(IReadOnlyList<PlayerLegalActionState> candidates)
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

        private static AppConfig CreateLiteConfig(bool enableL1, string? modelDir, ulong seed)
        {
            return new AppConfig
            {
                localLiteMode = true,
                enableLocalLiteL1 = enableL1,
                localLiteL1ModelDir = modelDir,
                localLiteValidationMode = true,
                localLiteCaptureTelemetry = true,
                hasLocalLiteSeed = true,
                localLiteSeed = seed,
                targetFrameRate = 60,
                pumpBarrierTimeoutMs = 2000,
                closeTimeoutMs = 3000,
                cancelObservationMs = 100
            };
        }

        private static IEnumerator WaitUntil(Func<bool> predicate, float timeoutSeconds, string description)
        {
            DateTime deadline = DateTime.UtcNow.AddSeconds(timeoutSeconds);
            while (!predicate())
            {
                if (DateTime.UtcNow >= deadline)
                {
                    Assert.Fail("Timed out waiting for: " + description);
                    yield break;
                }
                yield return null;
            }
        }
    }
}
