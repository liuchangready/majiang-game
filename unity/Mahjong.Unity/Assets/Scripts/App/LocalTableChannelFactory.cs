#nullable enable
using System;
using System.Threading;
using System.Threading.Tasks;
using Mahjong.Client;
using Mahjong.LocalHost;
using Mahjong.Unity.AiPreflight;
using Mahjong.Unity.Platform;

namespace Mahjong.Unity.App
{
    /// <summary>
    /// Platform-facing ticket source attached to a real local channel. The ticket is
    /// an opaque one-process, one-use handle; it is never logged, persisted in the
    /// outbox or exposed to UI code.
    /// </summary>
    public interface ILocalTableTicketSource
    {
        string SessionTicket { get; }
    }

    /// <summary>
    /// Local match control seam implemented by <see cref="LocalTableChannelFactory"/>
    /// when the opt-in full-match driver enabled match mode. Round completion is
    /// recorded through the accepted <see cref="LocalMatchCoordinator"/>; the
    /// normal single-round composition never touches this surface.
    /// </summary>
    public interface ILocalMatchControl
    {
        /// <summary>Current durable match snapshot, or null before the first open.</summary>
        LocalMatchSnapshot? CurrentMatch { get; }

        /// <summary>
        /// Commits the terminal result of the currently open round into the match
        /// state, without closing the session-owned channel. The caller must close
        /// or shut down that session before opening the next round.
        /// </summary>
        Task<LocalMatchSnapshot> RecordRoundCompletionAsync(CancellationToken cancellationToken);

        /// <summary>Hidden-tile-free runtime diagnostics for the local PlayMode fixture.</summary>
        string DescribeRuntimeForTest();
    }

    public interface ILocalRoomViewerFactory
    {
        Task<ITableChannel> CreateRoomViewerAsync(LocalRoomViewerRole role, int seatId, CancellationToken cancellationToken);
        Task CloseRoomAsync(CancellationToken cancellationToken);
    }

    public interface ILocalLiteOutboxScope
    {
        string CurrentOutboxDirectory { get; }
    }

    public enum LocalRoomViewerRole : byte
    {
        Player = 0,
        Spectator = 1
    }

    /// <summary>
    /// Production local table composition root. It is the only place in the Unity
    /// project that calls the accepted pure .NET <see cref="LocalTableHost"/> facade.
    ///
    /// <para>
    /// Resource acquisition happens exactly once, when the channel's first
    /// <c>OpenAsync</c> runs. Creating the factory/ticket/channel allocates no
    /// directory, file, lease or host actor; a pre-cancelled request therefore
    /// creates none of them and propagates the caller's
    /// <see cref="OperationCanceledException"/> unchanged.
    /// </para>
    ///
    /// <para>
    /// The room id is stable across process restarts and the absolute local save
    /// directory is captured on the Unity main thread. The client outbox is a
    /// different directory supplied by <see cref="AppComposition"/>.
    /// </para>
    ///
    /// <para>
    /// Opt-in full-match mode is a process-level switch set by
    /// <see cref="LocalFullMatchPlayerDriver"/> before the application composition
    /// is created. When enabled, every channel is one round of the accepted
    /// <see cref="LocalMatchCoordinator"/> match instead of a standalone local
    /// host; the normal application never enables it.
    /// </para>
    /// </summary>
    public sealed class LocalTableChannelFactory : ITableChannelFactory, ILocalMatchControl, ILocalRoomViewerFactory, ILocalLiteOutboxScope
    {
        public const string DefaultRoomId = "local-main";
        public const string ClientBuild = "unity-p42b-localhost";

        private static int _matchModeEnabled;
        private static int _privacyRoomModeEnabled;
        private static string? _playerActionScenario;

        private string _roomId;
        private readonly string _ownerInstanceId;
        private readonly string _saveDirectory;
        private readonly string _outboxRoot;
        private readonly bool _localLiteMode;
        private readonly AppConfig _config;
        private readonly SynchronizationContext? _unitySyncContext;
        private readonly int _mainThreadId;
        private readonly TimeSpan _leaseDuration;
#if UNITY_EDITOR
        private readonly Func<ITableChannel, ITableChannel>? _channelDecoratorForTest;
        private readonly Func<Func<Task>, Task>? _roomDisposeForTest;
        public string? LiteFixtureRoundIdForTest { get; set; }
        public Action? OnAfterL1LoadedBeforePublishForTest { get; set; }
        public int L1SessionCreateCountForTest { get; private set; }
        public int L1SessionDisposeCountForTest { get; private set; }
        public string? L1StreamingAssetsRootOverrideForTest { get; set; }

        public async Task<(string StateVersion, string Audit)> ReadPhysicalAuditForTestAsync(CancellationToken cancellationToken)
        {
            LocalTableRecoveryCapture capture = await LocalTableHost
                .CaptureRecoveryAsync(_saveDirectory, cancellationToken).ConfigureAwait(false);
            return (capture.Facts.StateVersion, LocalPlayerActionScenario.ReadPhysicalAudit(
                capture.AuthoritySaveBytes, capture.CheatStatePayload));
        }
#endif
        private readonly SemaphoreSlim _matchGate = new SemaphoreSlim(1, 1);
        private readonly SemaphoreSlim _roomGate = new SemaphoreSlim(1, 1);

        private LocalMatchCoordinator? _match;
        private LocalTableRoom? _room;
        private LocalLiteL1LoadResult? _activeRoomL1;
        private LocalLiteL1TelemetryCollector? _activeRoomTelemetry;
        private LocalLiteL1RoomDiagnosticsSnapshot? _lastRoomL1Diagnostics;
        private LocalLiteL1TimingSample[] _lastRoomTimingSamples = Array.Empty<LocalLiteL1TimingSample>();
        private Task? _roomCloseTask;
        private string? _nextScenario;
        private string _nextCharacterId = "player";
        private int _seededRoomSequence;
        private ulong? _nextRoundSeed;

        public LocalTableChannelFactory(
            AppConfig config,
            UnityAppPaths paths,
            string? roomId = null,
            string? ownerInstanceId = null,
            TimeSpan? leaseDuration = null
#if UNITY_EDITOR
            , Func<ITableChannel, ITableChannel>? channelDecoratorForTest = null,
            Func<Func<Task>, Task>? roomDisposeForTest = null
#endif
            )
        {
            if (config == null) throw new ArgumentNullException(nameof(config));
            if (paths == null) throw new ArgumentNullException(nameof(paths));

            _roomId = string.IsNullOrWhiteSpace(roomId) ? DefaultRoomId : roomId!;
            _ownerInstanceId = string.IsNullOrWhiteSpace(ownerInstanceId)
                ? "unity-local-" + Guid.NewGuid().ToString("N")
                : ownerInstanceId!;
            _saveDirectory = paths.LocalSaveDirectory;
            _outboxRoot = paths.OutboxDirectory;
            _localLiteMode = config.localLiteMode;
            _config = config;
            _unitySyncContext = SynchronizationContext.Current;
            _mainThreadId = Thread.CurrentThread.ManagedThreadId;
            _leaseDuration = leaseDuration ?? TimeSpan.FromMinutes(10);
#if UNITY_EDITOR
            _channelDecoratorForTest = channelDecoratorForTest;
            _roomDisposeForTest = roomDisposeForTest;
#endif
        }

        /// <summary>
        /// True only when the opt-in full-match driver selected match composition for
        /// this process. Normal launches leave it false and keep the accepted
        /// single-round local host path exactly unchanged.
        /// </summary>
        public static bool MatchModeEnabled => Volatile.Read(ref _matchModeEnabled) == 1;

        /// <summary>
        /// Process-level opt-in. Must run before <c>AppComposition</c> is created; the
        /// full-match driver calls it from a RuntimeInitializeOnLoadMethod. It is not a
        /// product setting and is never persisted.
        /// </summary>
        public static void EnableMatchMode()
        {
            Interlocked.Exchange(ref _matchModeEnabled, 1);
        }

        /// <summary>
        /// Test/process-isolation reset for the opt-in switch. PlayMode fixtures
        /// must restore the normal single-round composition after their own test.
        /// </summary>
        public static void DisableMatchModeForTest()
        {
            Interlocked.Exchange(ref _matchModeEnabled, 0);
        }

        /// <summary>
        /// Explicit process-level test opt-in for one frozen C04 Player action.
        /// Only the five named scenarios are accepted. The default application
        /// never sets this switch and retains the ordinary random local deal.
        /// </summary>
        public static void EnablePlayerActionScenario(string scenarioId)
        {
            // Validate the closed scenario set and fixture construction before
            // AppComposition can acquire any channel resources.
            LocalPlayerActionScenario.ValidateScenario(scenarioId);
            if (MatchModeEnabled)
                throw new InvalidOperationException("A C04 action fixture cannot be combined with full-match mode.");
            Interlocked.Exchange(ref _playerActionScenario, scenarioId);
        }

        public static void DisablePlayerActionScenarioForTest()
        {
            Interlocked.Exchange(ref _playerActionScenario, null);
        }

        public static void EnableC04PrivacyRoomMode()
        {
            if (MatchModeEnabled) throw new InvalidOperationException("C04 privacy room mode cannot be combined with full-match mode.");
            Interlocked.Exchange(ref _privacyRoomModeEnabled, 1);
        }

        public static void DisableC04PrivacyRoomModeForTest()
        {
            Interlocked.Exchange(ref _privacyRoomModeEnabled, 0);
        }

        /// <summary>Stable room id used by the single local production table.</summary>
        public string RoomId => _roomId;

        /// <summary>Absolute directory the pure .NET host owns; never the outbox.</summary>
        public string SaveDirectory => _saveDirectory;

        /// <summary>Every Lite round gets a separate durable outbox scope; prior evidence is retained.</summary>
        public string CurrentOutboxDirectory => _localLiteMode
            ? System.IO.Path.Combine(_outboxRoot, _roomId)
            : _outboxRoot;

        /// <summary>
        /// Diagnostic/read-only lifecycle probe: true while this factory still owns a cached
        /// room (its lease, actor and driver). A single-viewer owner releases it on a clean
        /// session shutdown; explicit multi-viewer rooms stay owned until every viewer leaves.
        /// </summary>
        public bool IsRoomOpen => Volatile.Read(ref _room) != null;

        public LocalMatchSnapshot? CurrentMatch
        {
            get
            {
                LocalMatchCoordinator? match = Volatile.Read(ref _match);
                return match?.Snapshot;
            }
        }

        public string DescribeRuntimeForTest()
        {
            LocalMatchCoordinator? match = Volatile.Read(ref _match);
            return match?.DescribeRuntimeForTest() ?? "match=null";
        }

        public Task<ITableChannel> CreateAsync(
            TableTransportKind kind,
            CancellationToken cancellationToken)
        {
            // Pre-cancel is a pure failure: no options/validation, no ticket, no
            // directory, no lease, no actor. Preserve the caller's token.
            if (cancellationToken.IsCancellationRequested)
            {
                return Task.FromCanceled<ITableChannel>(cancellationToken);
            }

            if (kind != TableTransportKind.Local)
            {
                return Task.FromException<ITableChannel>(
                    new NotSupportedException("Only the local transport is wired in P4.2-B."));
            }

            if (MatchModeEnabled)
            {
                if (!string.IsNullOrEmpty(Volatile.Read(ref _playerActionScenario)))
                    return Task.FromException<ITableChannel>(new InvalidOperationException(
                        "A C04 action fixture cannot be combined with full-match mode."));
                return CreateMatchRoundAsync(cancellationToken);
            }

            return CreateCoreAsync(cancellationToken);
        }

        private async Task<ITableChannel> CreateMatchRoundAsync(CancellationToken cancellationToken)
        {
            await _matchGate.WaitAsync(cancellationToken).ConfigureAwait(false);
            try
            {
                LocalMatchCoordinator? match = Volatile.Read(ref _match);
                if (match == null)
                {
                    var options = new LocalMatchHostOptions
                    {
                        SaveDirectory = _saveDirectory,
                        MatchId = _roomId,
                        RulesetVersion = 1,
                        OwnerInstanceId = _ownerInstanceId,
                        LeaseDuration = _leaseDuration
                    };

                    match = await LocalMatchCoordinator.OpenAsync(options, cancellationToken)
                        .ConfigureAwait(false);
                    Volatile.Write(ref _match, match);
                }

                // OpenRoundAsync returns the already-open round when the current
                // session was not completed; after RecordRoundCompletionAsync it
                // creates a new durable actor with the next roundId.
                LocalMatchRound round = await match.OpenRoundAsync(cancellationToken).ConfigureAwait(false);
                return new LocalTableTicketChannel(round.Channel, round.Ticket);
            }
            finally
            {
                _matchGate.Release();
            }
        }

        public async Task<LocalMatchSnapshot> RecordRoundCompletionAsync(CancellationToken cancellationToken)
        {
            if (!MatchModeEnabled)
            {
                throw new InvalidOperationException("Match mode is not enabled for this process.");
            }

            await _matchGate.WaitAsync(cancellationToken).ConfigureAwait(false);
            try
            {
                LocalMatchCoordinator? match = Volatile.Read(ref _match);
                if (match == null)
                {
                    throw new InvalidOperationException("No local match has been opened.");
                }

                return await match.RecordRoundCompletionAsync(cancellationToken).ConfigureAwait(false);
            }
            finally
            {
                _matchGate.Release();
            }
        }

        private async Task<ITableChannel> CreateCoreAsync(CancellationToken cancellationToken)
        {
            LocalTableRoom room = await GetOrOpenRoomAsync(cancellationToken).ConfigureAwait(false);
            LocalTableConnectionTicket ticket = room.CreatePlayerTicket(0);
            ITableChannel channel = await room.ConnectAsync(ticket, cancellationToken).ConfigureAwait(false);
#if UNITY_EDITOR
            if (_channelDecoratorForTest != null) channel = _channelDecoratorForTest(channel);
#endif
            return new LocalTableTicketChannel(channel, ticket.Value);
        }

        public async Task<ITableChannel> CreateRoomViewerAsync(
            LocalRoomViewerRole role,
            int seatId,
            CancellationToken cancellationToken)
        {
            LocalTableRoom room = await GetOrOpenRoomAsync(cancellationToken).ConfigureAwait(false);
            LocalTableConnectionTicket ticket = role == LocalRoomViewerRole.Spectator
                ? room.CreateSpectatorTicket()
                : room.CreatePlayerTicket(seatId);
            ITableChannel channel = await room.ConnectAsync(ticket, cancellationToken).ConfigureAwait(false);
#if UNITY_EDITOR
            if (_channelDecoratorForTest != null) channel = _channelDecoratorForTest(channel);
#endif
            return new LocalTableTicketChannel(channel, ticket.Value);
        }

        public async Task CloseRoomAsync(CancellationToken cancellationToken)
        {
            if (!await _roomGate.WaitAsync(TimeSpan.FromSeconds(3), cancellationToken).ConfigureAwait(false))
                throw new TimeoutException("Local room is still opening; refusing to overlap another host.");
            try
            {
                LocalTableRoom? room = _room;
                if (room == null) return;
                Task close = _roomCloseTask ??= BeginRoomDisposeAsync(room);
                Task completed = await Task.WhenAny(close, Task.Delay(TimeSpan.FromSeconds(3), cancellationToken)).ConfigureAwait(false);
                if (!ReferenceEquals(completed, close))
                    throw new TimeoutException("Local room shutdown exceeded 3000 ms; the host remains quarantined.");
                await close.ConfigureAwait(false);
                LocalLiteL1LoadResult? l1ToDispose = SnapshotActiveRoomL1DiagnosticsLocked(room);
                await DisposeL1OnMainThreadAsync(l1ToDispose).ConfigureAwait(false);
                if (l1ToDispose != null)
                {
                    await l1ToDispose.WaitForNativeDrainAsync(TimeSpan.FromMilliseconds(200)).ConfigureAwait(false);
                    if (_lastRoomL1Diagnostics != null)
                    {
                        _lastRoomL1Diagnostics.SessionDisposed = l1ToDispose.IsSessionDisposed;
                    }
                }
                _room = null;
                _roomCloseTask = null;
            }
            finally { _roomGate.Release(); }
        }

        private LocalLiteL1LoadResult? SnapshotActiveRoomL1DiagnosticsLocked(LocalTableRoom room)
        {
            LocalLiteL1LoadResult? l1ToDispose = _activeRoomL1;
            if (_activeRoomL1 != null || _activeRoomTelemetry != null || _localLiteMode)
            {
                LocalLiteL1RoomDiagnosticsSnapshot snap = LocalLiteL1Runtime.CaptureRoomDiagnostics(
                    room,
                    _activeRoomL1,
                    _activeRoomTelemetry);
                LocalLiteL1TimingSample[] samples = _activeRoomTelemetry != null
                    ? _activeRoomTelemetry.SnapshotTimings()
                    : Array.Empty<LocalLiteL1TimingSample>();
                _lastRoomL1Diagnostics = snap;
                _lastRoomTimingSamples = samples;
            }
            _activeRoomL1 = null;
            _activeRoomTelemetry = null;
            return l1ToDispose;
        }

        public LocalLiteL1RoomDiagnosticsSnapshot GetActiveOrLastL1Diagnostics()
        {
            LocalTableRoom? room = Volatile.Read(ref _room);
            if (room != null)
            {
                return LocalLiteL1Runtime.CaptureRoomDiagnostics(room, _activeRoomL1, _activeRoomTelemetry);
            }
            return _lastRoomL1Diagnostics ?? new LocalLiteL1RoomDiagnosticsSnapshot();
        }

        public LocalLiteL1TimingSample[] GetActiveOrLastL1TimingSamples()
        {
            LocalLiteL1TelemetryCollector? collector = Volatile.Read(ref _activeRoomTelemetry);
            if (collector != null)
            {
                return collector.SnapshotTimings();
            }
            return _lastRoomTimingSamples;
        }

        public Task<LocalLiteL1ConservationSnapshot> CaptureRoundConservationAsync(CancellationToken cancellationToken) =>
            LocalLiteL1Runtime.CaptureRoundConservationAsync(_saveDirectory, cancellationToken);

        private Task BeginRoomDisposeAsync(LocalTableRoom room)
        {
#if UNITY_EDITOR
            if (_roomDisposeForTest != null)
                return _roomDisposeForTest(() => room.DisposeAsync().AsTask());
#endif
            return room.DisposeAsync().AsTask();
        }

        /// <summary>Bind the next standalone Lite game to a fresh room and optional manual fixture.</summary>
        public Task PrepareLocalLiteGameAsync(string? scenarioId, CancellationToken cancellationToken) =>
            PrepareLocalLiteGameAsync(scenarioId, "player", cancellationToken);

        public async Task PrepareLocalLiteGameAsync(string? scenarioId, string characterId, CancellationToken cancellationToken)
        {
            if (scenarioId != null) LocalPlayerActionScenario.ValidateScenario(scenarioId);
            if (characterId != "player" && characterId != "octopus") throw new ArgumentOutOfRangeException(nameof(characterId));
            await _roomGate.WaitAsync(cancellationToken).ConfigureAwait(false);
            try
            {
                if (_room != null)
                    throw new InvalidOperationException("The previous local room is still open; refusing to create a second host.");
                Interlocked.Exchange(ref _playerActionScenario, null);
                if (_config.localLiteValidationMode && _config.hasLocalLiteSeed)
                {
                    int seq = Interlocked.Increment(ref _seededRoomSequence);
                    _nextRoundSeed = _config.localLiteSeed + (ulong)(seq - 1);
                }
                else
                {
                    _nextRoundSeed = null;
                }
                _roomId = "local-lite-" + Guid.NewGuid().ToString("N");
                _nextScenario = scenarioId;
                _nextCharacterId = characterId;
            }
            finally { _roomGate.Release(); }
        }

        private async Task<LocalTableRoom> GetOrOpenRoomAsync(CancellationToken cancellationToken)
        {
            await _roomGate.WaitAsync(cancellationToken).ConfigureAwait(false);
            try
            {
                if (_room != null) return _room;
                var options = new LocalTableHostOptions
                {
                    SaveDirectory = _saveDirectory,
                    RoomId = _roomId,
                    RulesetVersion = 1,
                    OwnerInstanceId = _ownerInstanceId,
                    PlayerCharacterId = _nextCharacterId,
                    ConfirmSeatZeroDraw = _localLiteMode,
                    LeaseDuration = _leaseDuration,
                    AutoFlushInterval = TimeSpan.FromMilliseconds(500),
                    Ai = new LocalAiOptions
                    {
                        ProfileId = ConfiguredProfile,
                        AllowCheats = false
                    },
                    SeatPlan = Volatile.Read(ref _privacyRoomModeEnabled) == 1
                        ? LocalTableSeatPlan.AllFourHumanSeats
                        : LocalTableSeatPlan.SingleHumanSeatZero
                };
                string? scenario = _nextScenario ?? Interlocked.Exchange(ref _playerActionScenario, null);
                _nextScenario = null;
                if (!string.IsNullOrEmpty(scenario))
                {
                    if (_localLiteMode)
                    {
                        string uniqueRoundId = "c04-" + scenario + "-lite-" + Guid.NewGuid().ToString("N");
#if UNITY_EDITOR
                        uniqueRoundId = LiteFixtureRoundIdForTest ?? uniqueRoundId;
#endif
                        LocalPlayerActionScenario.ConfigureHostOptions(options, scenario!, uniqueRoundId);
                    }
                    else
                    {
                        LocalPlayerActionScenario.ConfigureHostOptions(options, scenario!);
                    }
                }
                cancellationToken.ThrowIfCancellationRequested();
                ulong? roundSeed = (_localLiteMode && _config.localLiteValidationMode)
                    ? (_nextRoundSeed ?? (_config.hasLocalLiteSeed ? _config.localLiteSeed : (ulong?)null))
                    : (ulong?)null;
                if (roundSeed.HasValue)
                {
                    options.Environment = LocalHostEnvironment.CreateSeeded(roundSeed.Value);
                    options.Ai.Seed = roundSeed.Value;
                }

                LocalLiteL1LoadResult? l1Result = null;
                LocalLiteL1TelemetryCollector? telemetryCollector = null;
                bool requireTrustedBinding = _config.localLiteRequireTrustedBinding;
#if !UNITY_EDITOR
                requireTrustedBinding = true;
#endif
                if (_localLiteMode && _config.enableLocalLiteL1)
                {
                    var l1Config = new LocalLiteL1Config
                    {
                        Enabled = true,
                        ResourceDirectory = string.IsNullOrWhiteSpace(_config.localLiteL1ModelDir)
                            ? "LocalLiteL1"
                            : _config.localLiteL1ModelDir!,
                        ExpectedModelVersion = _config.localLiteL1ExpectedModelVersion,
                        MaxSoftBudgetMs = _config.localLiteL1MaxSoftBudgetMs > 0.0 ? _config.localLiteL1MaxSoftBudgetMs : 30.0,
                        SubmitReserveMs = _config.localLiteL1SubmitReserveMs >= 0.0 ? _config.localLiteL1SubmitReserveMs : 22.0,
                        MinRemainingMsForInference = _config.localLiteL1MinRemainingMs >= 0L ? _config.localLiteL1MinRemainingMs : 15L,
                        AllowFaultInjection = _config.localLiteValidationMode,
                        InjectTimeoutCount = _config.localLiteValidationMode ? _config.localLiteL1InjectTimeoutCount : 0,
                        InjectTimeoutDelayMs = _config.localLiteValidationMode ? _config.localLiteL1InjectTimeoutDelayMs : 0,
                        BackendPreference = _config.localLiteL1Backend ?? string.Empty,
#if UNITY_EDITOR
                        StreamingAssetsRootOverrideForTest = L1StreamingAssetsRootOverrideForTest,
#endif
                        RequireTrustedBinding = requireTrustedBinding
                    };
                    l1Result = await LoadLocalLiteL1OnMainThreadAsync(l1Config, cancellationToken).ConfigureAwait(false);
                    try
                    {
                        telemetryCollector = LocalLiteL1Runtime.CreateTelemetryCollector();
                        l1Result.ConfigureHostOptions(options, telemetryCollector, roundSeed);
                        _room = await LocalTableHost.OpenRoomAsync(options, cancellationToken).ConfigureAwait(false);
                        _activeRoomL1 = l1Result;
                        _activeRoomTelemetry = telemetryCollector;
                        return _room;
                    }
                    catch
                    {
                        await DisposeL1OnMainThreadAsync(l1Result).ConfigureAwait(false);
                        throw;
                    }
                }
                else if (_localLiteMode && _config.localLiteValidationMode && _config.localLiteCaptureTelemetry)
                {
                    telemetryCollector = LocalLiteL1Runtime.CreateTelemetryCollector();
                    options.AiDecisionObserver = telemetryCollector;
                    options.AiTimingObserver = telemetryCollector;
                }

                _room = await LocalTableHost.OpenRoomAsync(options, cancellationToken).ConfigureAwait(false);
                _activeRoomL1 = null;
                _activeRoomTelemetry = telemetryCollector;
                return _room;
            }
            finally { _roomGate.Release(); }
        }

        private Task<LocalLiteL1LoadResult> LoadLocalLiteL1OnMainThreadAsync(
            LocalLiteL1Config config,
            CancellationToken cancellationToken)
        {
            if (Thread.CurrentThread.ManagedThreadId == _mainThreadId || _unitySyncContext == null)
            {
                cancellationToken.ThrowIfCancellationRequested();
                LocalLiteL1LoadResult inlineResult = LocalLiteL1Runtime.LoadAndWarmup(config);
#if UNITY_EDITOR
                if (inlineResult.Loaded) L1SessionCreateCountForTest++;
                OnAfterL1LoadedBeforePublishForTest?.Invoke();
#endif
                if (cancellationToken.IsCancellationRequested)
                {
                    DisposeLoadedL1(inlineResult);
                    cancellationToken.ThrowIfCancellationRequested();
                }
                return Task.FromResult(inlineResult);
            }

            var tcs = new TaskCompletionSource<LocalLiteL1LoadResult>(TaskCreationOptions.RunContinuationsAsynchronously);
            CancellationTokenRegistration reg = default;
            if (cancellationToken.CanBeCanceled)
            {
                reg = cancellationToken.Register(() => tcs.TrySetCanceled(cancellationToken));
            }

            _unitySyncContext.Post(_ =>
            {
                LocalLiteL1LoadResult? created = null;
                try
                {
                    if (cancellationToken.IsCancellationRequested)
                    {
                        tcs.TrySetCanceled(cancellationToken);
                        return;
                    }

                    created = LocalLiteL1Runtime.LoadAndWarmup(config);
#if UNITY_EDITOR
                    if (created.Loaded) L1SessionCreateCountForTest++;
                    OnAfterL1LoadedBeforePublishForTest?.Invoke();
#endif
                    if (cancellationToken.IsCancellationRequested || !tcs.TrySetResult(created))
                    {
                        DisposeLoadedL1(created);
                        tcs.TrySetCanceled(cancellationToken);
                        return;
                    }
                }
                catch (Exception ex)
                {
                    DisposeLoadedL1(created);
                    tcs.TrySetException(ex);
                }
                finally
                {
                    reg.Dispose();
                }
            }, null);
            return tcs.Task;
        }

        private void DisposeLoadedL1(LocalLiteL1LoadResult? l1Result)
        {
            if (l1Result == null) return;
            bool wasLoadedAndNotDisposed = l1Result.Loaded && !l1Result.IsSessionDisposed;
            l1Result.Dispose();
#if UNITY_EDITOR
            if (wasLoadedAndNotDisposed && l1Result.IsSessionDisposed)
            {
                L1SessionDisposeCountForTest++;
            }
#endif
        }

        private Task DisposeL1OnMainThreadAsync(LocalLiteL1LoadResult? l1Result)
        {
            if (l1Result == null)
            {
                return Task.CompletedTask;
            }

            if (Thread.CurrentThread.ManagedThreadId == _mainThreadId || _unitySyncContext == null)
            {
                DisposeLoadedL1(l1Result);
                return Task.CompletedTask;
            }

            var tcs = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            _unitySyncContext.Post(_ =>
            {
                try
                {
                    DisposeLoadedL1(l1Result);
                    tcs.TrySetResult(true);
                }
                catch (Exception ex)
                {
                    tcs.TrySetException(ex);
                }
            }, null);
            return tcs.Task;
        }

        private string ConfiguredProfile => _localLiteMode ? LocalAiProfiles.Basic : LocalAiProfiles.LegacyHeuristic;

        private sealed class LocalTableTicketChannel : ITableChannel, ILocalTableTicketSource
        {
            private readonly ITableChannel _inner;

            public LocalTableTicketChannel(ITableChannel inner, string sessionTicket)
            {
                _inner = inner ?? throw new ArgumentNullException(nameof(inner));
                SessionTicket = sessionTicket ?? throw new ArgumentNullException(nameof(sessionTicket));
            }

            public string SessionTicket { get; }

            public bool IsOpen => _inner.IsOpen;

            public Task OpenAsync(TableChannelConnectRequest request, CancellationToken cancellationToken) =>
                _inner.OpenAsync(request, cancellationToken);

            public Task SendAsync(ReadOnlyMemory<byte> wireEnvelope, CancellationToken cancellationToken) =>
                _inner.SendAsync(wireEnvelope, cancellationToken);

            public async Task<ReadOnlyMemory<byte>> ReceiveAsync(CancellationToken cancellationToken)
            {
                ReadOnlyMemory<byte> wire = await _inner.ReceiveAsync(cancellationToken).ConfigureAwait(false);
                C04PrivacyProbe.RecordInbound(wire);
                return wire;
            }

            public Task CloseAsync(TableChannelCloseReason reason, CancellationToken cancellationToken) =>
                _inner.CloseAsync(reason, cancellationToken);
        }
    }
}
