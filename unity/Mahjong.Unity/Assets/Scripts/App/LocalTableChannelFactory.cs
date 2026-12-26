#nullable enable
using System;
using System.Collections.Generic;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using Mahjong.Client;
using Mahjong.LocalHost;
using Mahjong.Domain;
using Mahjong.Domain.Cheat;
using Mahjong.Domain.Stacking;
using Mahjong.Unity.Platform;
using Mahjong.Unity.UI;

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
        private static int _matchFixtureKindForTest;
        private static int _privacyRoomModeEnabled;
        private static string? _playerActionScenario;

        private string _roomId;
        private readonly string _ownerInstanceId;
        private readonly string _saveDirectory;
        private readonly string _outboxRoot;
        private readonly bool _localLiteMode;
#if G2_LOCAL_LITE && UNITY_STANDALONE_WIN && !UNITY_EDITOR
        private readonly string _localAiRoot;
        private static readonly long[] LiteModelCalls = new long[4];
        private static readonly long[] LiteModelApplied = new long[4];
        private static readonly long[] LiteModelFallbacks = new long[4];
        private static readonly long[] LiteForcedSelected = new long[4];
        private static readonly long[] LiteForcedApplied = new long[4];
        private static readonly long[] LiteFallbackApplied = new long[4];
        internal static long ModelCallsForSeat(int seat) => Interlocked.Read(ref LiteModelCalls[seat]);
        internal static long ModelAppliedForSeat(int seat) => Interlocked.Read(ref LiteModelApplied[seat]);
        internal static long ModelFallbacksForSeat(int seat) => Interlocked.Read(ref LiteModelFallbacks[seat]);
        internal static long ForcedSelectedForSeat(int seat) => Interlocked.Read(ref LiteForcedSelected[seat]);
        internal static long ForcedAppliedForSeat(int seat) => Interlocked.Read(ref LiteForcedApplied[seat]);
        internal static long FallbackAppliedForSeat(int seat) => Interlocked.Read(ref LiteFallbackApplied[seat]);
#endif
        private readonly TimeSpan _leaseDuration;
#if UNITY_EDITOR
        private readonly Func<ITableChannel, ITableChannel>? _channelDecoratorForTest;
        private readonly Func<Func<Task>, Task>? _roomDisposeForTest;
        public string? LiteFixtureRoundIdForTest { get; set; }
        public int? LiteDeterministicSeedForTest { get; set; }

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
        private MatchLength? _productMatchLength;
        private SeatCharacters? _productCharacters;
        private LocalTableRoom? _room;
        private Task? _roomCloseTask;
        private string? _nextScenario;
        private string _nextCharacterId = "player";
        private ShuffleTarget? _nextOpeningShuffleTarget;
        private IReadOnlyList<ShuffleSelection?>? _nextOpeningSelections;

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
#if G2_LOCAL_LITE && UNITY_STANDALONE_WIN && !UNITY_EDITOR
            _localAiRoot = Path.Combine(UnityEngine.Application.streamingAssetsPath, "LocalAi1300");
#endif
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
            Interlocked.Exchange(ref _matchFixtureKindForTest, (int)LocalMatchFixtureKind.None);
        }

        internal static void SetMatchFixtureForTest(LocalMatchFixtureKind kind)
        {
            Interlocked.Exchange(ref _matchFixtureKindForTest, (int)kind);
        }

        public void EnableTileMarkCrossRoundFixtureForTest()
        {
            LiteFixtureKindForTest = LocalMatchFixtureKind.TileMarkCrossRoundTrackingV1;
        }

        internal LocalMatchFixtureKind LiteFixtureKindForTest { get; set; } = LocalMatchFixtureKind.None;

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
        public string CurrentOutboxDirectory => !_localLiteMode ? _outboxRoot :
            _productMatchLength.HasValue
                ? Path.Combine(_outboxRoot, _roomId, _match?.Snapshot.RoundId ?? "opening")
                : Path.Combine(_outboxRoot, _roomId);

        public bool ProductMatchActive => _productMatchLength.HasValue;
        internal SeatCharacters? ActiveMatchCharacters => Volatile.Read(ref _match)?.SeatCharacters;

        public async Task BeginProductMatchAsync(MatchLength length, CancellationToken cancellationToken,
            SeatCharacters? characters = null)
        {
            if (length != MatchLength.Tonpuusen && length != MatchLength.Hanchan)
                throw new ArgumentOutOfRangeException(nameof(length));
            if (MatchModeEnabled)
                throw new InvalidOperationException("The full-match driver already owns match composition.");
            await _matchGate.WaitAsync(cancellationToken).ConfigureAwait(false);
            try
            {
                if (_match != null || _productMatchLength.HasValue || _room != null)
                    throw new InvalidOperationException("A local game is already active.");
                // MatchId is repeated in the round directory and room save name.
                // A short prefix retains the full 128-bit GUID and keeps atomic
                // save paths below the Windows legacy path limit.
                _roomId = "m-" + Guid.NewGuid().ToString("N");
                _productCharacters = characters;
                _productMatchLength = length;
            }
            finally { _matchGate.Release(); }
        }

        public async Task EndProductMatchAsync(CancellationToken cancellationToken)
        {
            await _matchGate.WaitAsync(cancellationToken).ConfigureAwait(false);
            try
            {
                if (!_productMatchLength.HasValue) return;
                LocalMatchCoordinator? match = _match;
                if (match != null) await match.DisposeAsync().ConfigureAwait(false);
                _match = null;
                _productMatchLength = null;
                _productCharacters = null;
            }
            finally { _matchGate.Release(); }
        }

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

        public bool TryGetTerminalRoundResult(
            out string roundId,
            out IReadOnlyList<long> finalScores,
            out IReadOnlyList<long> totalDeltas)
        {
            LocalTableRoom? room = Volatile.Read(ref _room);
            if (room != null && room.TryGetTerminalResult(out roundId, out finalScores, out totalDeltas))
            {
                return true;
            }

            LocalMatchSnapshot? match = CurrentMatch;
            if (match != null && match.Records != null && match.Records.Count > 0)
            {
                int lastIdx = match.Records.Count - 1;
                LocalMatchRoundRecord last = match.Records[lastIdx];
                if (last.FinalScores.Count == 4)
                {
                    IReadOnlyList<long> prev = lastIdx > 0 && match.Records[lastIdx - 1].FinalScores.Count == 4
                        ? match.Records[lastIdx - 1].FinalScores
                        : new long[] { 25_000L, 25_000L, 25_000L, 25_000L };
                    var deltas = new long[4];
                    for (int i = 0; i < 4; i++)
                    {
                        deltas[i] = last.FinalScores[i] - prev[i];
                    }
                    roundId = last.RoundId;
                    finalScores = last.FinalScores;
                    totalDeltas = Array.AsReadOnly(deltas);
                    return true;
                }
            }

            roundId = string.Empty;
            finalScores = Array.Empty<long>();
            totalDeltas = Array.Empty<long>();
            return false;
        }

        public Mahjong.Unity.UI.LocalLiteRoundSettlementSummary WithTerminalYaku(Mahjong.Unity.UI.LocalLiteRoundSettlementSummary result)
        {
            var room = Volatile.Read(ref _room);
            if (room == null) return result;
            if (room.TryGetTerminalYaku(result.RoundId, result.WinnerSeat, out var lines, out int han, out string cap))
                result = result.WithWinDisplay(lines, han, cap);
            return result.WithRevealedFaces(room.TerminalShowdown(result.RoundId, result.WinnerSeat));
        }

        public bool TryGetTerminalWinPayments(string roundId, out int winnerSeat, out int loserSeat,
            out IReadOnlyList<long> settlementDeltas)
        {
            LocalTableRoom? room = Volatile.Read(ref _room);
            if (room != null && room.TryGetTerminalWinPayments(roundId, out winnerSeat, out loserSeat, out settlementDeltas))
                return true;
            LocalMatchCoordinator? match = Volatile.Read(ref _match);
            if (match != null && match.TryGetRecordedWinPayments(roundId, out winnerSeat, out loserSeat, out settlementDeltas))
                return true;
            winnerSeat = -1;
            loserSeat = -1;
            settlementDeltas = Array.Empty<long>();
            return false;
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

            if (MatchModeEnabled || ProductMatchActive)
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
                    var fixtureKind = LiteFixtureKindForTest != LocalMatchFixtureKind.None
                        ? LiteFixtureKindForTest
                        : (LocalMatchFixtureKind)Volatile.Read(ref _matchFixtureKindForTest);
                    var options = new LocalMatchHostOptions
                    {
                        SaveDirectory = _saveDirectory,
                        MatchId = _roomId,
                        RulesetVersion = 1,
                        OwnerInstanceId = _ownerInstanceId,
                        LeaseDuration = _leaseDuration,
                        RevealMarkedTileLocations = _localLiteMode,
                        RevealLocalWallPositions = _localLiteMode,
                        FixtureKind = fixtureKind
                    };
#if UNITY_EDITOR
                    if (LiteDeterministicSeedForTest.HasValue)
                    {
                        var rng = new Random(LiteDeterministicSeedForTest.Value);
                        var rngGate = new object();
                        options.Environment = new LocalHostEnvironment
                        {
                            NextInt = bound => { lock (rngGate) { return rng.Next(bound); } },
                            NextDouble = () => { lock (rngGate) { return rng.NextDouble(); } }
                        };
                    }
#endif

                    if (_productMatchLength.HasValue)
                    {
                        options.GameRules = GameRuleConfig.Product(_productMatchLength.Value);
                        options.SeatCharacters = _productCharacters;
                        options.RoundAiFactory = () => CreateProductRoundAi(fixtureKind);
#if G2_LOCAL_LITE && UNITY_STANDALONE_WIN && !UNITY_EDITOR
                        options.AiDecisionObserver = new LiteModelDiagnostics();
#endif
                    }

                    match = await LocalMatchCoordinator.OpenAsync(options, cancellationToken)
                        .ConfigureAwait(false);
                    Volatile.Write(ref _match, match);
                }

                if (_productMatchLength.HasValue)
                    match.ConfigureNextRound(_nextCharacterId, false, _nextOpeningSelections);

                // OpenRoundAsync returns the already-open round when the current
                // session was not completed; after RecordRoundCompletionAsync it
                // creates a new durable actor with the next roundId.
                LocalMatchRound round = await match.OpenRoundAsync(cancellationToken).ConfigureAwait(false);
                _nextOpeningSelections = null;
                return new LocalTableTicketChannel(round.Channel, round.Ticket);
            }
            finally
            {
                _matchGate.Release();
            }
        }

        public async Task<LocalMatchSnapshot> RecordRoundCompletionAsync(CancellationToken cancellationToken)
        {
            if (!MatchModeEnabled && !ProductMatchActive)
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
                _room = null;
                _roomCloseTask = null;
            }
            finally { _roomGate.Release(); }
        }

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
            => await PrepareLocalLiteGameAsync(scenarioId, characterId, null, cancellationToken);

        public async Task PrepareLocalLiteGameAsync(string? scenarioId, string characterId, ShuffleTarget? target, CancellationToken cancellationToken)
            => await PrepareLocalLiteGameAsync(scenarioId, characterId, target, null, cancellationToken);

        public async Task PrepareLocalLiteGameAsync(string? scenarioId, string characterId,
            ShuffleTarget? target, IReadOnlyList<ShuffleSelection?>? selections, CancellationToken cancellationToken)
        {
            if (scenarioId != null) LocalPlayerActionScenario.ValidateScenario(scenarioId);
            if (!Mahjong.Domain.Cheat.PlayerCharacterIds.IsSupported(characterId)) throw new ArgumentOutOfRangeException(nameof(characterId));
            if (target.HasValue && (!ShuffleTargetRules.IsDefined(target.Value) || scenarioId != null))
                throw new ArgumentOutOfRangeException(nameof(target));
            if (selections != null && (selections.Count != 4 || scenarioId != null || target.HasValue))
                throw new ArgumentOutOfRangeException(nameof(selections));
            await _roomGate.WaitAsync(cancellationToken).ConfigureAwait(false);
            try
            {
                if (_room != null)
                    throw new InvalidOperationException("The previous local room is still open; refusing to create a second host.");
                Interlocked.Exchange(ref _playerActionScenario, null);
                if (!_productMatchLength.HasValue)
                    _roomId = "local-lite-" + Guid.NewGuid().ToString("N");
                _nextScenario = scenarioId;
                _nextCharacterId = characterId;
                _nextOpeningShuffleTarget = target;
                _nextOpeningSelections = selections;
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
                    OpeningShuffleTarget = _nextOpeningShuffleTarget,
                    OpeningSelections = _nextOpeningSelections,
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
                _nextOpeningShuffleTarget = null;
                _nextOpeningSelections = null;
                if (_localLiteMode && string.IsNullOrEmpty(scenario))
                {
                    options.UseFourSecondTurns = true;
                    options.CheatLifecycleMode = CheatLifecycleMode.RuntimeArming;
                    options.RevealMarkedTileLocations = true;
                    options.RevealLocalWallPositions = true;
                }
#if G2_LOCAL_LITE && UNITY_STANDALONE_WIN && !UNITY_EDITOR
                // Normal local play uses the Domain's automatic normal/rinshan draw
                // path. Keep explicit draw confirmation in scripted action fixtures.
                if (_localLiteMode && string.IsNullOrEmpty(scenario))
                    options.ConfirmSeatZeroDraw = false;
#endif
#if G2_LOCAL_LITE && UNITY_STANDALONE_WIN && !UNITY_EDITOR
                if (_localLiteMode && Volatile.Read(ref _privacyRoomModeEnabled) != 1 && !MatchModeEnabled && string.IsNullOrEmpty(scenario))
                {
                    for (int seat = 0; seat < 4; seat++)
                    {
                        Interlocked.Exchange(ref LiteModelCalls[seat], 0);
                        Interlocked.Exchange(ref LiteModelApplied[seat], 0);
                        Interlocked.Exchange(ref LiteModelFallbacks[seat], 0);
                        Interlocked.Exchange(ref LiteForcedSelected[seat], 0);
                        Interlocked.Exchange(ref LiteForcedApplied[seat], 0);
                        Interlocked.Exchange(ref LiteFallbackApplied[seat], 0);
                    }
                    options.Ai.DiscardDelay = LocalDiscardDelay;
                    options.Ai.Local1300RunnerFactory = CreateModelRunner;
                    options.AiDecisionObserver = new LiteModelDiagnostics();
                }
#endif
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
                _room = await LocalTableHost.OpenRoomAsync(options, cancellationToken).ConfigureAwait(false);
                return _room;
            }
            finally { _roomGate.Release(); }
        }

        private string ConfiguredProfile => _localLiteMode ? LocalAiProfiles.Basic : LocalAiProfiles.LegacyHeuristic;

        private static readonly TimeSpan LocalDiscardDelay = TimeSpan.FromSeconds(2);

        private LocalAiOptions CreateProductRoundAi(LocalMatchFixtureKind fixtureKind = LocalMatchFixtureKind.None)
        {
            var ai = new LocalAiOptions
            {
                ProfileId = LocalAiProfiles.RandomCheatBasic,
                AllowCheats = true,
                MaxSpendPerRound = GameRuleConfig.ProductAiMaxSpendPerRound
            };
#if G2_LOCAL_LITE && UNITY_STANDALONE_WIN && !UNITY_EDITOR
            if (fixtureKind == LocalMatchFixtureKind.None)
            {
                ai.DiscardDelay = LocalDiscardDelay;
                ai.Local1300RunnerFactory = CreateModelRunner;
            }
#endif
            return ai;
        }

#if G2_LOCAL_LITE && UNITY_STANDALONE_WIN && !UNITY_EDITOR
        private Mahjong.Ai.IModelRunner CreateModelRunner() =>
            new Mahjong.Ai.Onnx.Local1300CpuRunner(Path.Combine(_localAiRoot, "model.onnx"));

        private sealed class LiteModelDiagnostics : ILocalAiDecisionObserver
        {
            private static readonly Lazy<string> EncoderHash = new Lazy<string>(() =>
            {
                using var sha = System.Security.Cryptography.SHA256.Create();
                using var file = File.OpenRead(typeof(Mahjong.Ai.Local1300V4Encoder).Assembly.Location);
                return BitConverter.ToString(sha.ComputeHash(file)).Replace("-", "").ToLowerInvariant();
            });

            public void OnDecision(LocalAiDecisionRecord record)
            {
                if (record.Seat >= 0 && record.Seat < 4)
                {
                    if (record.ReasonCode == "ORDINARY_MODEL_CALLS" && long.TryParse(record.Detail, out long calls)) Interlocked.Add(ref LiteModelCalls[record.Seat], calls);
                    if (record.ReasonCode == "ORDINARY_MODEL_APPLIED") Interlocked.Increment(ref LiteModelApplied[record.Seat]);
                    if (record.ReasonCode == "ORDINARY_POLICY_FALLBACK") Interlocked.Increment(ref LiteModelFallbacks[record.Seat]);
                    if (record.ReasonCode == "ORDINARY_FORCED_SELECTED") Interlocked.Increment(ref LiteForcedSelected[record.Seat]);
                    if (record.ReasonCode == "ORDINARY_FORCED_APPLIED") Interlocked.Increment(ref LiteForcedApplied[record.Seat]);
                    if (record.ReasonCode == "ORDINARY_FALLBACK_APPLIED") Interlocked.Increment(ref LiteFallbackApplied[record.Seat]);
                }
                if (record.ReasonCode == "ORDINARY_MODEL_INFERRED" || record.ReasonCode == "ORDINARY_MODEL_CALLS" || record.ReasonCode == "ORDINARY_MODEL_APPLIED" ||
                    record.ReasonCode == "ORDINARY_FORCED_SELECTED" || record.ReasonCode == "ORDINARY_FORCED_APPLIED" ||
                    record.ReasonCode == "ORDINARY_POLICY_FALLBACK" || record.ReasonCode == "ORDINARY_POLICY_STALE" ||
                    record.ReasonCode == "ORDINARY_POLICY_NOT_APPLIED" || record.ReasonCode == "ORDINARY_FALLBACK_APPLIED" ||
                    record.ReasonCode == "ORDINARY_FALLBACK_NOT_APPLIED")
                    UnityEngine.Debug.Log("LOCAL_AI1300 seat=" + record.Seat + " version=" + record.StateVersion +
                        " reason=" + record.ReasonCode + " detail=" + record.Detail +
                        (record.ReasonCode == "ORDINARY_MODEL_INFERRED"
                            ? " verified_model_sha256=" + Mahjong.Ai.Local1300V4Encoder.ModelSha256 +
                              " verified_encoder_sha256=" + EncoderHash.Value : string.Empty));
            }
        }
#endif

        private sealed class LocalTableTicketChannel : ITableChannel, ILocalTableTicketSource, ILocalWallPositionSource, ILocalFreshOpeningSource
        {
            private readonly ITableChannel _inner;

            public LocalTableTicketChannel(ITableChannel inner, string sessionTicket)
            {
                _inner = inner ?? throw new ArgumentNullException(nameof(inner));
                SessionTicket = sessionTicket ?? throw new ArgumentNullException(nameof(sessionTicket));
            }

            public string SessionTicket { get; }

            public bool IsOpen => _inner.IsOpen;
            public bool IsInitialOpeningConnection => _inner is ILocalFreshOpeningSource source && source.IsInitialOpeningConnection;
            public bool TryConsumeFreshOpening(out ulong version, out ulong sequence)
            {
                version = 0; sequence = 0;
                return _inner is ILocalFreshOpeningSource source && source.TryConsumeFreshOpening(out version, out sequence);
            }

            public bool TryGetLocalWallPositions(string sessionId, string roundId, int seat, ulong bindingEpoch,
                ulong stateVersion, ulong eventSeq, ulong streamVersion, ulong projectionSeq, out Mahjong.Contracts.LocalWallPositionView? positions)
            {
                positions = null;
                return _inner is ILocalWallPositionSource source && source.TryGetLocalWallPositions(sessionId, roundId,
                    seat, bindingEpoch, stateVersion, eventSeq, streamVersion, projectionSeq, out positions);
            }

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
