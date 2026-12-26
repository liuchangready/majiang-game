using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Mahjong.Client;
using Mahjong.Contracts;
using Mahjong.Domain;
using Mahjong.Domain.Cheat;
using Mahjong.Domain.Stacking;
using Mahjong.TableRuntime;

namespace Mahjong.LocalHost
{
    /// <summary>Marker for a rejection before any match result was recorded.</summary>
    public static class LocalRoundRecordFailure
    {
        public const string NotTerminalMarker = "LOCAL_ROUND_NOT_TERMINAL_BEFORE_RECORD";
        internal static InvalidOperationException NotTerminal()
        {
            var error = new InvalidOperationException("The round has not reached its authoritative terminal result.");
            error.Data[NotTerminalMarker] = true;
            return error;
        }
    }

    /// <summary>Opt-in deterministic multi-round match fixtures for automated verification.</summary>
    public enum LocalMatchFixtureKind
    {
        None = 0,
        TileMarkCrossRoundTrackingV1 = 1
    }

    /// <summary>Match-level local host options. Each round still uses its own durable room.</summary>
    public sealed class LocalMatchHostOptions
    {
        public string SaveDirectory { get; set; } = string.Empty;
        public string MatchId { get; set; } = string.Empty;
        public int RulesetVersion { get; set; } = 1;
        public string OwnerInstanceId { get; set; } = Guid.NewGuid().ToString("N");
        public TimeSpan LeaseDuration { get; set; } = TimeSpan.FromMinutes(10);
        public LocalHostEnvironment? Environment { get; set; }
        public CheatLifecycleMode CheatLifecycleMode { get; set; } = CheatLifecycleMode.RuntimeArming;

        /// <summary>Optional immutable four-seat assignment for the entire match.</summary>
        public SeatCharacters? SeatCharacters { get; set; }

        public int SnailSeatMask { get; set; }
        public int SkunkSeatMask { get; set; }
        public int OwlSeatMask { get; set; }
        public Func<string, IReadOnlyCollection<int>>? ConfirmedSeeThroughSeats { get; set; }
        public bool RevealMarkedTileLocations { get; set; }

        public bool RevealLocalWallPositions { get; set; }

        public LocalMatchFixtureKind FixtureKind { get; set; } = LocalMatchFixtureKind.None;

        public GameRuleConfig? GameRules { get; set; }
        public MatchRuleConfig? Rules { get; set; }

        /// <summary>Use the single-player budget for new deals. Replay and standalone hosts keep their own economy.</summary>
        public bool UseSinglePlayerBudget { get; set; }

        /// <summary>Seat plan for every new round; all-computer is supported for automation.</summary>
        public LocalTableSeatPlan SeatPlan { get; set; } = LocalTableSeatPlan.SingleHumanSeatZero;

        public LocalAiOptions Ai { get; set; } = new LocalAiOptions();

        /// <summary>Creates a fresh AI policy for each round when the policy owns disposable resources.</summary>
        public Func<LocalAiOptions>? RoundAiFactory { get; set; }

        public ILocalAiDecisionObserver? AiDecisionObserver { get; set; }

        public bool DeclareAgariYameAtFinalRound { get; set; }

        /// <summary>
        /// Test-only deterministic round seam. Production leaves this null and uses the trusted
        /// environment wall; acceptance tests may inject a legal, repeatable wall while the
        /// coordinator still owns persistence, progression and score/stick carry-over.
        /// </summary>
        internal Func<LocalMatchState, LocalTableHostOptions, RoundStateMachine>? RoundFactory { get; set; }

        internal void Validate()
        {
            LocalTableHostPaths.ResolveSaveDirectory(SaveDirectory);
            if (SeatPlan == null || Ai == null)
            {
                throw new LocalTableException(LocalTableErrorKind.InvalidOptions, "SeatPlan/Ai must not be null.");
            }

            Ai.Validate();
            if (GameRules?.IsProduct == true && (Rules != null || UseSinglePlayerBudget))
                throw new LocalTableException(LocalTableErrorKind.InvalidOptions, "Product rules cannot be combined with legacy rule options.");
            if (string.IsNullOrWhiteSpace(MatchId) || MatchId.Length > 64)
            {
                throw new LocalTableException(LocalTableErrorKind.InvalidOptions, "MatchId must be 1..64 characters.");
            }

            for (int i = 0; i < MatchId.Length; i++)
            {
                char c = MatchId[i];
                if (!((c >= 'a' && c <= 'z') || (c >= 'A' && c <= 'Z') || (c >= '0' && c <= '9') ||
                      c == '-' || c == '_' || c == '.'))
                {
                    throw new LocalTableException(LocalTableErrorKind.InvalidOptions, "MatchId contains an unsafe character.");
                }
            }

            if (RulesetVersion < 1)
            {
                throw new LocalTableException(LocalTableErrorKind.InvalidOptions, "RulesetVersion must be positive.");
            }
        }
    }

    /// <summary>One match round handle. The caller owns the returned channel/session.</summary>
    public sealed class LocalMatchRound
    {
        internal LocalMatchRound(LocalTableChannel channel, string ticket, string roomId, string roundId, int ordinal)
        {
            Channel = channel;
            Ticket = ticket;
            RoomId = roomId;
            RoundId = roundId;
            Ordinal = ordinal;
        }

        public ITableChannel Channel { get; }
        public string Ticket { get; }
        public string RoomId { get; }
        public string RoundId { get; }
        public int Ordinal { get; }
    }

    /// <summary>Read-only match snapshot for UI/acceptance assertions.</summary>
    public sealed class LocalMatchSnapshot
    {
        public LocalMatchSnapshot(
            string matchId,
            int ordinal,
            string roundId,
            int dealerSeat,
            int roundWind,
            int roundNumber,
            int honba,
            IReadOnlyList<long> scores,
            IReadOnlyList<long> finalScores,
            int riichiSticks,
            bool finished,
            string finishReason,
            IReadOnlyList<RankingEntry> rankings,
            IReadOnlyList<LocalMatchRoundRecord> records)
        {
            MatchId = matchId;
            Ordinal = ordinal;
            RoundId = roundId;
            DealerSeat = dealerSeat;
            RoundWind = roundWind;
            RoundNumber = roundNumber;
            Honba = honba;
            Scores = scores;
            FinalScores = finalScores;
            RiichiSticks = riichiSticks;
            Finished = finished;
            FinishReason = finishReason;
            Rankings = rankings;
            Records = records;
        }

        public string MatchId { get; }
        public int Ordinal { get; }
        public string RoundId { get; }
        public int DealerSeat { get; }
        public int RoundWind { get; }
        public int RoundNumber { get; }
        public int Honba { get; }
        public IReadOnlyList<long> Scores { get; }
        public IReadOnlyList<long> FinalScores { get; }
        public int RiichiSticks { get; }
        public bool Finished { get; }
        public string FinishReason { get; }
        public IReadOnlyList<RankingEntry> Rankings { get; }
        public IReadOnlyList<LocalMatchRoundRecord> Records { get; }

        /// <summary>
        /// Domain-free final seat order for presentation/Unity consumers that must not
        /// reference Mahjong.Domain. It is a projection of the authoritative rankings.
        /// </summary>
        public IReadOnlyList<int> RankingSeats
        {
            get
            {
                var seats = new int[Rankings.Count];
                for (int i = 0; i < Rankings.Count; i++)
                {
                    seats[i] = Rankings[i].Seat;
                }

                return Array.AsReadOnly(seats);
            }
        }

        /// <summary>Domain-free final score order aligned with <see cref="RankingSeats"/>.</summary>
        public IReadOnlyList<long> RankingScores
        {
            get
            {
                var scores = new long[Rankings.Count];
                for (int i = 0; i < Rankings.Count; i++)
                {
                    scores[i] = Rankings[i].Score;
                }

                return Array.AsReadOnly(scores);
            }
        }
    }

    public sealed class LocalMatchRoundRecord
    {
        public LocalMatchRoundRecord(
            string roundId,
            string resultId,
            RoundOutcomeKind outcomeKind,
            int winnerSeat,
            int loserSeat,
            IReadOnlyList<long> finalScores,
            int remainingRiichiSticks)
        {
            RoundId = roundId;
            ResultId = resultId;
            OutcomeKind = outcomeKind;
            WinnerSeat = winnerSeat;
            LoserSeat = loserSeat;
            FinalScores = finalScores;
            RemainingRiichiSticks = remainingRiichiSticks;
        }

        public string RoundId { get; }
        public string ResultId { get; }
        public RoundOutcomeKind OutcomeKind { get; }
        public int WinnerSeat { get; }
        public int LoserSeat { get; }
        public IReadOnlyList<long> FinalScores { get; }
        public int RemainingRiichiSticks { get; }

        /// <summary>Domain-free outcome code for platform consumers.</summary>
        public string OutcomeCode => OutcomeKind.ToString();
    }

    /// <summary>
    /// Persistent local match coordinator. It reuses the accepted Domain MatchProgression for
    /// next-round/score/honba/riichi/finish decisions and opens a completely new durable
    /// store/actor for every round, so a terminal round is never revived.
    /// </summary>
    public sealed class LocalMatchCoordinator : IAsyncDisposable
    {
        private readonly LocalMatchHostOptions _options;
        private readonly LocalSnapshotFacts _facts;
        private readonly ITableClock _clock;
        private readonly string _statePath;
        private readonly string _lockPath;
        private FileStream? _lockStream;
        private readonly object _gate = new object();

        private LocalMatchState _state;
        private LocalTableChannel? _channel;
        private Mahjong.Domain.Rules.RoundSettlementCalculation? _recoveredSettlement;
        private bool _recoveredSettlementConflict;
        private string? _paymentRoundId;
        private int _paymentWinner = -1, _paymentLoser = -1;
        private IReadOnlyList<long> _paymentDeltas = Array.Empty<long>();

        public bool TryGetRecordedWinPayments(string roundId, out int winner, out int loser, out IReadOnlyList<long> deltas)
        {
            lock (_gate)
            {
                winner = -1; loser = -1; deltas = Array.Empty<long>();
                if (_disposed || string.IsNullOrEmpty(roundId) || !string.Equals(_paymentRoundId, roundId, StringComparison.Ordinal))
                    return false;
                winner = _paymentWinner; loser = _paymentLoser; deltas = _paymentDeltas;
                return true;
            }
        }
        private string? _ticket;
        private string _nextCharacterId = "player";
        private bool _nextConfirmSeatZeroDraw;
        private IReadOnlyList<ShuffleSelection?>? _nextOpeningSelections;
        private TileMarkState? _carriedTileMarks;
        private bool _disposed;

        /// <summary>The persisted match-wide assignment, or null for a legacy match.</summary>
        public SeatCharacters? SeatCharacters { get { lock (_gate) { return _state.SeatCharacters; } } }

        /// <summary>Sets the fresh round's private opening choices before its host is opened.</summary>
        public void ConfigureNextRound(string characterId, bool confirmSeatZeroDraw,
            IReadOnlyList<ShuffleSelection?>? openingSelections)
        {
            lock (_gate)
            {
                ThrowIfDisposed();
                if (_channel?.IsOpen == true)
                    throw new InvalidOperationException("The current match round is still open.");
                if (!Mahjong.Domain.Cheat.PlayerCharacterIds.IsSupported(characterId))
                    throw new ArgumentOutOfRangeException(nameof(characterId));
                if (openingSelections != null && openingSelections.Count != 4)
                    throw new ArgumentOutOfRangeException(nameof(openingSelections));
                if (_state.SeatCharacters != null && !string.Equals(_state.SeatCharacters.ForSeat(0), characterId, StringComparison.Ordinal))
                    throw new ArgumentException("The seat-zero character differs from the match assignment.", nameof(characterId));
                _nextCharacterId = characterId;
                _nextConfirmSeatZeroDraw = confirmSeatZeroDraw;
                _nextOpeningSelections = openingSelections == null ? null :
                    Array.AsReadOnly(new[] { openingSelections[0], openingSelections[1],
                        openingSelections[2], openingSelections[3] });
            }
        }

        private LocalMatchCoordinator(
            LocalMatchHostOptions options,
            LocalSnapshotFacts facts,
            ITableClock clock,
            string statePath,
            string lockPath,
            FileStream lockStream,
            LocalMatchState state)
        {
            _options = options;
            _facts = facts;
            _clock = clock;
            _statePath = statePath;
            _lockPath = lockPath;
            _lockStream = lockStream;
            _state = state;
            _carriedTileMarks = state.CarriedTileMarks;
        }

        public static ValueTask<LocalMatchCoordinator> OpenAsync(
            LocalMatchHostOptions options,
            CancellationToken cancellationToken = default)
        {
            if (options == null)
            {
                throw new ArgumentNullException(nameof(options));
            }

            options.Validate();
            cancellationToken.ThrowIfCancellationRequested();
            string root = LocalTableHostPaths.ResolveSaveDirectory(options.SaveDirectory);
            Directory.CreateDirectory(root);
            string statePath = Path.Combine(root, options.MatchId + ".match");
            string lockPath = statePath + ".lock";
            FileStream lockStream;
            try
            {
                lockStream = new FileStream(lockPath, FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None);
            }
            catch (IOException exception)
            {
                throw new LocalTableException(
                    LocalTableErrorKind.LeaseConflict,
                    "The match is already open by another coordinator/process.",
                    exception);
            }

            try
            {
                LocalHostEnvironment environment = options.Environment ?? LocalHostEnvironment.System;
                var facts = new LocalSnapshotFacts(environment, environment.ResolveClock());
                LocalMatchState? loaded = LocalMatchStateCodec.Load(statePath);
                LocalMatchState state = loaded ?? LocalMatchState.Create(options.MatchId, options.SeatCharacters, options.GameRules?.IsProduct == true ? options.GameRules : null);
                if (loaded != null && options.GameRules?.IsProduct == true &&
                    (loaded.GameRules == null || loaded.GameRules.Version != options.GameRules.Version || loaded.GameRules.Length != options.GameRules.Length))
                    throw new LocalTableException(LocalTableErrorKind.InvalidOptions, "The supplied rules differ from the saved match.");
                if (loaded?.GameRules != null && ((options.GameRules != null && !options.GameRules.IsProduct) || options.Rules != null || options.UseSinglePlayerBudget))
                    throw new LocalTableException(LocalTableErrorKind.InvalidOptions, "Legacy options cannot override a product match.");
                if (state.GameRules != null && state.SeatCharacters != null && state.GameRules.TraitsVersion != state.SeatCharacters.TraitsVersion)
                    throw new LocalTableException(LocalTableErrorKind.InvalidOptions, "Character traits differ from the product rules.");
                if (loaded != null && options.SeatCharacters != null && !options.SeatCharacters.Equals(loaded.SeatCharacters))
                    throw new LocalTableException(LocalTableErrorKind.InvalidOptions,
                        "The supplied seat characters differ from the saved match assignment.");
                if (loaded == null)
                {
                    LocalMatchStateCodec.Save(statePath, state, 0);
                }

                return new ValueTask<LocalMatchCoordinator>(
                    new LocalMatchCoordinator(
                        options,
                        facts,
                        environment.ResolveClock(),
                        statePath,
                        lockPath,
                        lockStream,
                        state));
            }
            catch
            {
                lockStream.Dispose();
                throw;
            }
        }

        public LocalMatchSnapshot Snapshot
        {
            get
            {
                lock (_gate)
                {
                    return _state.ToSnapshot();
                }
            }
        }

        public bool IsFinished => Snapshot.Finished;

        /// <summary>
        /// Read-only, hidden-tile-free runtime diagnostics for the local match
        /// fixture. It exposes host-visible phase/seat, per-seat control, pending
        /// decision ids and candidate counts so a PlayMode stall can be attributed
        /// without modifying the runtime owner files.
        /// </summary>
        public string DescribeRuntimeForTest()
        {
            try
            {
                LocalTableChannel? channel = _channel;
                if (channel?.RuntimeForMatch == null)
                {
                    return "runtime=null";
                }

                TableActor actor = channel.RuntimeForMatch.ActorForTest;
                TableSnapshot snapshot = actor
                    .GetSnapshotAsync(CancellationToken.None)
                    .GetAwaiter()
                    .GetResult();
                TableControlSnapshot control = actor
                    .GetControlSnapshotAsync(CancellationToken.None)
                    .GetAwaiter()
                    .GetResult();
                Mahjong.Domain.RoundStateMachine round = actor.GetRoundStateForHost();
                bool[] noFuriten = new bool[4];
                var builder = new System.Text.StringBuilder();
                builder.Append("phase=").Append(snapshot.Phase)
                    .Append(";seat=").Append(snapshot.CurrentSeat)
                    .Append(";state=").Append(snapshot.StateVersion.Value)
                    .Append(";wall=").Append(round.Tiles.WallRemaining);
                for (int seat = 0; seat < 4; seat++)
                {
                    string? pending = actor.GetPendingDecisionId(seat);
                    int pendingCandidates = actor.GetPendingDecisionCandidates(seat).Count;
                    int deriveCandidates = LocalCandidateProvider.DeriveTurnCandidates(
                        round, seat, noFuriten, noFuriten).Count;
                    int hand = round.Tiles.CountAt(Mahjong.Domain.TileZone.Hand, seat);
                    builder.Append(";s").Append(seat)
                        .Append(":kind=").Append(control.Seats[seat].Kind)
                        .Append(",epoch=").Append(control.Seats[seat].ControlEpoch)
                        .Append(",pending=").Append(pending ?? "-")
                        .Append(",pendingCandidates=").Append(pendingCandidates)
                        .Append(",deriveCandidates=").Append(deriveCandidates)
                        .Append(",hand=").Append(hand)
                        .Append(",cheatOffer=").Append(actor.HasActiveCheatOffer(seat));
                }

                if (snapshot.Phase == Mahjong.Domain.RoundPhase.ResponseWindow ||
                    snapshot.Phase == Mahjong.Domain.RoundPhase.ChankanWindow)
                {
                    Mahjong.Domain.RoundResponseWindow? window = round.Window;
                    builder.Append(";responseWindow=")
                        .Append(window == null ? "null" : window.EligibleSeats.Count.ToString());
                    if (window != null)
                    {
                        for (int i = 0; i < window.EligibleSeats.Count; i++)
                        {
                            int responseSeat = window.EligibleSeats[i];
                            int responseCandidates = LocalCandidateProvider.DeriveResponseCandidates(
                                round,
                                responseSeat,
                                window,
                                noFuriten,
                                noFuriten).Count;
                            builder.Append(";resp").Append(responseSeat)
                                .Append(":eligible=True")
                                .Append(",responded=").Append(window.HasResponded(responseSeat))
                                .Append(",responseCandidates=").Append(responseCandidates);
                        }
                    }
                }

                builder.Append(";driver=")
                    .Append(channel.RuntimeForMatch.DriverForTest.DescribeDriverForTest());

                return builder.ToString();
            }
            catch (Exception exception)
            {
                return "runtime-error=" + exception.GetType().Name + ":" + exception.Message;
            }
        }

        public async Task<LocalMatchRound> OpenRoundAsync(CancellationToken cancellationToken = default)
        {
            LocalMatchState state;
            LocalMatchRound? existing = null;
            string nextCharacterId;
            bool nextConfirmSeatZeroDraw;
            IReadOnlyList<ShuffleSelection?>? nextOpeningSelections;
            lock (_gate)
            {
                ThrowIfDisposed();
                state = _state;
                nextCharacterId = _nextCharacterId;
                nextConfirmSeatZeroDraw = _nextConfirmSeatZeroDraw;
                nextOpeningSelections = _nextOpeningSelections;
                if (state.Finished)
                {
                    throw new LocalTableException(LocalTableErrorKind.Unavailable, "The match is already finished.");
                }

                if (_channel != null && _ticket != null)
                {
                    if (_channel.IsOpen)
                    {
                        existing = new LocalMatchRound(
                            _channel,
                            _ticket,
                            state.CurrentRoomId,
                            state.CurrentRoundId,
                            state.Ordinal);
                    }
                    else
                    {
                        // A platform session owner closed the previous channel after a
                        // transient stream stall. Re-open the same durable round below;
                        // this is recovery, not a new round or a new match.
                        var closedSettlement = _channel.ClosedSettlementForMatch;
                        if (_recoveredSettlement != null &&
                            !string.Equals(_recoveredSettlement.SourceRoundId, state.CurrentRoundId, StringComparison.Ordinal))
                        {
                            _recoveredSettlement = null;
                            _recoveredSettlementConflict = false;
                        }
                        if (closedSettlement != null &&
                            string.Equals(closedSettlement.SourceRoundId, state.CurrentRoundId, StringComparison.Ordinal))
                        {
                            if (_recoveredSettlement != null &&
                                (!string.Equals(_recoveredSettlement.ResultId, closedSettlement.ResultId, StringComparison.Ordinal) ||
                                 _recoveredSettlement.SourceVersion != closedSettlement.SourceVersion ||
                                 _recoveredSettlement.SourceFingerprint != closedSettlement.SourceFingerprint))
                            {
                                _recoveredSettlement = null;
                                _recoveredSettlementConflict = true;
                            }
                            else if (!_recoveredSettlementConflict) _recoveredSettlement = closedSettlement;
                        }
                        _channel = null;
                        _ticket = null;
                    }
                }
            }

            if (existing != null)
            {
                return existing;
            }

            string root = Path.Combine(
                LocalTableHostPaths.ResolveSaveDirectory(_options.SaveDirectory),
                _options.MatchId,
                "r" + state.Ordinal.ToString(System.Globalization.CultureInfo.InvariantCulture));
            var roundOptions = new LocalTableHostOptions
            {
                SaveDirectory = root,
                RoomId = state.CurrentRoomId,
                RulesetVersion = _options.RulesetVersion,
                OwnerInstanceId = _options.OwnerInstanceId,
                LeaseDuration = _options.LeaseDuration,
                Environment = _options.Environment,
                SeatPlan = _options.SeatPlan,
                Ai = _options.RoundAiFactory?.Invoke() ?? _options.Ai,
                AiDecisionObserver = _options.AiDecisionObserver,
                PlayerCharacterId = state.SeatCharacters?.ForSeat(0) ?? nextCharacterId,
                SeatCharacters = state.SeatCharacters,
                SnailSeatMask = _options.SnailSeatMask,
                SkunkSeatMask = _options.SkunkSeatMask,
                OwlSeatMask = _options.OwlSeatMask,
                ConfirmedSeeThroughSeats = _options.ConfirmedSeeThroughSeats,
                ConfirmSeatZeroDraw = nextConfirmSeatZeroDraw,
                OpeningSelections = nextOpeningSelections,
                UseFourSecondTurns = true,
                GameRules = state.GameRules,
                RequireSavedGameRulesMatch = true,
                CheatLifecycleMode = state.GameRules?.LifecycleMode ?? _options.CheatLifecycleMode,
                RevealMarkedTileLocations = _options.RevealMarkedTileLocations,
                RevealLocalWallPositions = _options.RevealLocalWallPositions,
                CheatEconomy = state.GameRules?.Economy ?? (_options.UseSinglePlayerBudget
                    ? LocalSnapshotFacts.CreateEconomy(CheatEconomyConfig.SinglePlayerInitialPoints(
                        _options.Rules?.Length ?? MatchLength.Hanchan))
                    : LocalSnapshotFacts.CheatEconomy),
                CarriedTileMarks = _carriedTileMarks
            };
            // Only a new deal may resolve the opening choices and award owl points.
            roundOptions.FreshRound = () =>
            {
                RoundStateMachine initialRound = _options.RoundFactory != null
                    ? _options.RoundFactory(state, roundOptions)
                    : _options.FixtureKind == LocalMatchFixtureKind.TileMarkCrossRoundTrackingV1
                        ? CreateCrossRoundTrackingRound(state, roundOptions)
                        : _facts.CreateRound(
                        roundOptions,
                        state.CurrentRoundId,
                        state.DealerSeat,
                        state.RoundWind,
                        state.RoundNumber,
                        state.Honba,
                        state.Scores,
                        state.RiichiSticks,
                        automaticFourWinds: true);
                if (!string.Equals(initialRound.RoundId, state.CurrentRoundId, StringComparison.Ordinal))
                {
                    throw new InvalidOperationException(
                        "The match round factory produced round '" + initialRound.RoundId +
                        "' but the coordinator expected '" + state.CurrentRoundId + "'.");
                }
                return initialRound;
            };
            var channel = (LocalTableChannel)await LocalTableHost.CreateChannelAsync(roundOptions, cancellationToken);
            string ticket = LocalTableHost.IssueTicket(roundOptions);
            lock (_gate)
            {
                ThrowIfDisposed();
                if (_channel != null)
                {
                    throw new InvalidOperationException("A match round is already open.");
                }

                _channel = channel;
                _paymentRoundId = null; _paymentWinner = -1; _paymentLoser = -1;
                _paymentDeltas = Array.Empty<long>();
                _ticket = ticket;
                _nextOpeningSelections = null;
            }

            return new LocalMatchRound(channel, ticket, state.CurrentRoomId, state.CurrentRoundId, state.Ordinal);
        }

        /// <summary>
        /// Commits the authoritative terminal result of the open round into the match and
        /// releases the coordinator's round handle so the next round can be opened. The
        /// concrete channel is closed exactly once by this method.
        /// </summary>
        public Task<LocalMatchSnapshot> CompleteRoundAsync(CancellationToken cancellationToken = default)
        {
            return CompleteRoundCoreAsync(closeChannel: true, cancellationToken);
        }

        /// <summary>
        /// Commits the terminal round result and advances the durable match state without
        /// closing the round channel. This is the seam a platform composition uses when the
        /// existing session owner (for example the Unity client lifecycle) still owns the
        /// channel and will close it itself. The caller must close the channel before the
        /// process exits; the returned snapshot is already durable.
        /// </summary>
        public Task<LocalMatchSnapshot> RecordRoundCompletionAsync(CancellationToken cancellationToken = default)
        {
            return CompleteRoundCoreAsync(closeChannel: false, cancellationToken);
        }

        private async Task<LocalMatchSnapshot> CompleteRoundCoreAsync(
            bool closeChannel,
            CancellationToken cancellationToken)
        {
            LocalTableChannel channel;
            lock (_gate)
            {
                ThrowIfDisposed();
                if (_channel == null)
                {
                    throw new InvalidOperationException("No match round is open.");
                }

                channel = _channel;
            }

            LocalTableRuntime runtime = channel.RuntimeForMatch
                ?? throw new InvalidOperationException("The round channel is not open.");
            RoundResult result = runtime.CurrentRoundResult
                ?? throw LocalRoundRecordFailure.NotTerminal();
            var currentCalculation = runtime.CurrentSettlementCalculation;
            bool conflictingCalculations = currentCalculation != null && _recoveredSettlement != null &&
                (!string.Equals(currentCalculation.ResultId, _recoveredSettlement.ResultId, StringComparison.Ordinal) ||
                 currentCalculation.SourceVersion != _recoveredSettlement.SourceVersion ||
                 currentCalculation.SourceFingerprint != _recoveredSettlement.SourceFingerprint);
            var calculation = _recoveredSettlementConflict || conflictingCalculations
                ? null : currentCalculation ?? _recoveredSettlement;
            TileMarkState? settledTileMarks = runtime.GetSettledTileMarkState();

            TileMarkState? carried = settledTileMarks != null && settledTileMarks.HasMatchData
                ? settledTileMarks
                : null;

            LocalMatchState next;
            lock (_gate)
            {
                if (!string.Equals(_state.CurrentRoundId, result.RoundId, StringComparison.Ordinal))
                {
                    throw new InvalidOperationException("The terminal round does not belong to the current match round.");
                }

                next = _state.ApplyResult(
                    result,
                    _options.MatchId,
                    _state.GameRules?.Match ?? _options.Rules,
                    _options.DeclareAgariYameAtFinalRound,
                    carried);
                LocalMatchStateCodec.Save(_statePath, next, _state.Version);
                _state = next;
                _recoveredSettlement = null;
                _recoveredSettlementConflict = false;
                _paymentRoundId = null; _paymentWinner = -1; _paymentLoser = -1;
                _paymentDeltas = Array.Empty<long>();
                if (calculation != null && calculation.Breakdown != null &&
                    string.Equals(calculation.SourceRoundId, result.RoundId, StringComparison.Ordinal) &&
                    string.Equals(calculation.ResultId, result.ResultId, StringComparison.Ordinal) &&
                    calculation.WinnerSeat >= 0 && calculation.WinnerSeat < 4 && calculation.Payments.Deltas.Count == 4)
                {
                    var values = new long[4];
                    for (int seat = 0; seat < 4; seat++) values[seat] = calculation.Payments.Deltas[seat];
                    _paymentRoundId = result.RoundId; _paymentWinner = calculation.WinnerSeat;
                    _paymentLoser = calculation.LoserSeat; _paymentDeltas = Array.AsReadOnly(values);
                }
                _carriedTileMarks = next.CarriedTileMarks;
                _ticket = null;
                _channel = null;
            }

            if (closeChannel)
            {
                await channel.CloseAsync(
                    new TableChannelCloseReason("MATCH_ROUND_DONE", true),
                    cancellationToken).ConfigureAwait(false);
            }

            return next.ToSnapshot();
        }

        public async ValueTask DisposeAsync()
        {
            LocalTableChannel? channel;
            lock (_gate)
            {
                if (_disposed)
                {
                    return;
                }

                _disposed = true;
                channel = _channel;
                _channel = null;
                _ticket = null;
            }

            if (channel != null)
            {
                try
                {
                    await channel.CloseAsync(
                        new TableChannelCloseReason("MATCH_DISPOSED", true),
                        CancellationToken.None).ConfigureAwait(false);
                }
                catch
                {
                }
            }
            try
            {
                _lockStream?.Dispose();
            }
            catch
            {
            }
            finally
            {
                _lockStream = null;
            }
        }

        private void ThrowIfDisposed()
        {
            if (_disposed)
            {
                throw new LocalTableException(LocalTableErrorKind.ChannelClosed, "The match coordinator is disposed.");
            }
        }

        private static RoundStateMachine CreateCrossRoundTrackingRound(LocalMatchState state, LocalTableHostOptions roundOptions)
        {
            int[] order;
            if (state.Ordinal <= 1)
            {
                order = BuildWallOrder(
                    dealerSeat: state.DealerSeat,
                    seatHands: new[]
                    {
                        new[] { 0, 1, 2, 4, 8, 12, 19, 20, 24, 28, 108, 109, 110 },
                        new[] { 36, 40, 44, 68, 72, 76, 80, 104, 112, 113, 116, 120, 128 },
                        new[] { 37, 41, 45, 69, 73, 77, 81, 105, 114, 115, 117, 121, 129 },
                        new[] { 38, 42, 46, 70, 74, 78, 82, 106, 118, 119, 92, 96, 130 }
                    },
                    dealerDraw: 32,
                    liveWallPrefix: new[] { 131, 132, 133, 124, 16, 125 });
            }
            else
            {
                order = BuildWallOrder(
                    dealerSeat: state.DealerSeat,
                    seatHands: new[]
                    {
                        new[] { 4, 5, 6, 8, 12, 16, 20, 24, 28, 100, 101, 102, 104 },
                        new[] { 32, 48, 52, 76, 77, 80, 84, 88, 113, 114, 115, 125, 126 },
                        new[] { 19, 37, 41, 45, 69, 74, 78, 81, 94, 116, 117, 121, 64 },
                        new[] { 0, 1, 36, 40, 44, 68, 75, 79, 82, 108, 112, 119, 120 }
                    },
                    dealerDraw: 123,
                    liveWallPrefix: new[] { 56, 130, 131, 105 });
            }

            var tiles = new TileId[order.Length];
            for (int i = 0; i < order.Length; i++)
            {
                tiles[i] = new TileId(order[i]);
            }

            var spec = new RoundSpec(
                state.CurrentRoundId,
                state.DealerSeat,
                state.RoundWind,
                state.RoundNumber,
                state.Honba,
                state.Scores,
                state.RiichiSticks,
                confirmSeatZeroDraw: roundOptions.ConfirmSeatZeroDraw,
                automaticFourWinds: true,
                automaticFourKans: true);
            return RoundStateMachine.CreateDealt(
                spec,
                TilePositionMap.CreateDealt(
                    RecordedRandomDraw.Create("tm-fixture-" + state.CurrentRoundId, tiles),
                    state.DealerSeat),
                RoundPhase.CheatWindow);
        }

        private static int[] BuildWallOrder(int dealerSeat, int[][] seatHands, int dealerDraw, int[] liveWallPrefix)
        {
            var wall = new int[TileId.Count];
            Array.Fill(wall, -1);
            var used = new HashSet<int>();

            void Place(int slot, int tileId)
            {
                if (!used.Add(tileId))
                {
                    throw new InvalidOperationException("Duplicate tile in deterministic fixture wall: " + tileId);
                }

                wall[slot] = tileId;
            }

            for (int k = 0; k < 4; k++)
            {
                int seat = (dealerSeat + k) % 4;
                int[] hand = seatHands[seat];
                int idx = 0;
                for (int round = 0; round < 3; round++)
                {
                    int baseSlot = round * 16 + 4 * k;
                    for (int i = 0; i < 4; i++)
                    {
                        Place(baseSlot + i, hand[idx++]);
                    }
                }

                Place(48 + k, hand[idx]);
            }

            Place(52, dealerDraw);
            for (int i = 0; i < liveWallPrefix.Length; i++)
            {
                Place(53 + i, liveWallPrefix[i]);
            }

            int nextUnused = 0;
            for (int slot = 0; slot < wall.Length; slot++)
            {
                if (wall[slot] >= 0) continue;
                while (!used.Add(nextUnused)) nextUnused++;
                wall[slot] = nextUnused;
            }

            return wall;
        }
    }

    internal sealed class LocalMatchState
    {
        public string MatchId { get; private set; } = string.Empty;
        public int Version { get; private set; }
        public int Ordinal { get; private set; }
        public string CurrentRoomId { get; private set; } = string.Empty;
        public string CurrentRoundId { get; private set; } = string.Empty;
        public int DealerSeat { get; private set; }
        public int RoundWind { get; private set; }
        public int RoundNumber { get; private set; }
        public int Honba { get; private set; }
        public int RiichiSticks { get; private set; }
        public long[] Scores { get; private set; } = Array.Empty<long>();
        public long[] FinalScores { get; private set; } = Array.Empty<long>();
        public bool Finished { get; private set; }
        public string FinishReason { get; private set; } = string.Empty;
        public List<RankingEntry> Rankings { get; private set; } = new List<RankingEntry>();
        public List<LocalMatchRoundRecord> Records { get; private set; } = new List<LocalMatchRoundRecord>();
        public TileMarkState? CarriedTileMarks { get; private set; }
        public SeatCharacters? SeatCharacters { get; private set; }
        public GameRuleConfig? GameRules { get; private set; }

        public static LocalMatchState Create(string matchId, SeatCharacters? seatCharacters = null, GameRuleConfig? gameRules = null)
        {
            var state = new LocalMatchState
            {
                MatchId = matchId,
                SeatCharacters = seatCharacters,
                GameRules = gameRules,
                Version = 1,
                Ordinal = 1,
                DealerSeat = 0,
                RoundWind = 1,
                RoundNumber = 0,
                Honba = 0,
                RiichiSticks = 0,
                Scores = new long[] { 25_000L, 25_000L, 25_000L, 25_000L }
            };
            state.CurrentRoomId = matchId + "-r1";
            state.CurrentRoundId = matchId + "-r1";
            return state;
        }

        public LocalMatchState ApplyResult(
            RoundResult result,
            string matchId,
            MatchRuleConfig? rules,
            bool declareAgariYameAtFinalRound,
            TileMarkState? carriedTileMarks = null)
        {
            if (Finished)
            {
                throw new InvalidOperationException("The match is already finished.");
            }

            for (int i = 0; i < Records.Count; i++)
            {
                if (string.Equals(Records[i].RoundId, result.RoundId, StringComparison.Ordinal))
                {
                    throw new InvalidOperationException("The round result has already been applied to the match state.");
                }
            }

            var records = new List<LocalMatchRoundRecord>(Records)
            {
                new LocalMatchRoundRecord(
                    result.RoundId,
                    result.ResultId,
                    result.Outcome.Kind,
                    result.Outcome.WinnerSeat,
                    result.Outcome.LoserSeat,
                    result.FinalScores,
                    result.RemainingRiichiSticks)
            };

            MatchRuleConfig effectiveRules = rules ?? new MatchRuleConfig();
            var progression = new MatchProgression(effectiveRules);
            bool agariYame = declareAgariYameAtFinalRound &&
                            RoundWind == effectiveRules.Winds[effectiveRules.Winds.Count - 1] &&
                            RoundNumber == effectiveRules.HandsPerWind - 1;
            ProgressionResult next = progression.NextRound(new ProgressionInput(
                DealerSeat,
                RoundWind,
                RoundNumber,
                Honba,
                result.FinalScores,
                result.Outcome,
                result.RemainingRiichiSticks,
                agariYame));

            var state = new LocalMatchState
            {
                MatchId = matchId,
                SeatCharacters = SeatCharacters,
                GameRules = GameRules,
                Version = checked(Version + 1),
                Ordinal = Ordinal,
                CurrentRoomId = CurrentRoomId,
                CurrentRoundId = CurrentRoundId,
                DealerSeat = DealerSeat,
                RoundWind = RoundWind,
                RoundNumber = RoundNumber,
                Honba = Honba,
                RiichiSticks = result.RemainingRiichiSticks,
                Scores = Copy(result.FinalScores),
                FinalScores = Array.Empty<long>(),
                Records = records
            };

            if (next is ProgressionResult.NextRound nextRound)
            {
                state.Ordinal = checked(Ordinal + 1);
                state.DealerSeat = nextRound.DealerSeat;
                state.RoundWind = nextRound.RoundWind;
                state.RoundNumber = nextRound.RoundNumber;
                state.Honba = nextRound.HonbaSticks;
                state.CurrentRoomId = matchId + "-r" + state.Ordinal.ToString(System.Globalization.CultureInfo.InvariantCulture);
                state.CurrentRoundId = state.CurrentRoomId;
                state.CarriedTileMarks = carriedTileMarks != null && carriedTileMarks.HasMatchData
                    ? carriedTileMarks
                    : null;
                return state;
            }

            var finished = (ProgressionResult.MatchFinished)next;
            state.Finished = true;
            state.FinalScores = Copy(finished.FinalScores);
            state.Rankings = new List<RankingEntry>(finished.Rankings);
            state.FinishReason = finished.Reason.ToString();
            state.CurrentRoomId = string.Empty;
            state.CurrentRoundId = string.Empty;
            state.CarriedTileMarks = null;
            return state;
        }

        public LocalMatchSnapshot ToSnapshot()
        {
            return new LocalMatchSnapshot(
                MatchId,
                Ordinal,
                CurrentRoundId,
                DealerSeat,
                RoundWind,
                RoundNumber,
                Honba,
                Copy(Scores),
                Copy(FinalScores),
                RiichiSticks,
                Finished,
                FinishReason,
                new List<RankingEntry>(Rankings),
                new List<LocalMatchRoundRecord>(Records));
        }

        internal void Restore(
            string matchId,
            int version,
            int ordinal,
            string roomId,
            string roundId,
            int dealer,
            int wind,
            int number,
            int honba,
            int sticks,
            long[] scores,
            long[] finalScores,
            bool finished,
            string finishReason,
            List<RankingEntry> rankings,
            List<LocalMatchRoundRecord> records,
            TileMarkState? carriedTileMarks = null,
            SeatCharacters? seatCharacters = null,
            GameRuleConfig? gameRules = null)
        {
            GameRules = gameRules;
            SeatCharacters = seatCharacters;
            MatchId = matchId;
            Version = version;
            Ordinal = ordinal;
            CurrentRoomId = roomId;
            CurrentRoundId = roundId;
            DealerSeat = dealer;
            RoundWind = wind;
            RoundNumber = number;
            Honba = honba;
            RiichiSticks = sticks;
            Scores = scores;
            FinalScores = finalScores;
            Finished = finished;
            FinishReason = finishReason;
            Rankings = rankings;
            Records = records;
            CarriedTileMarks = carriedTileMarks != null && carriedTileMarks.HasMatchData && !finished
                ? carriedTileMarks
                : null;
        }

        private static long[] Copy(IReadOnlyList<long> values)
        {
            var copy = new long[values.Count];
            for (int i = 0; i < values.Count; i++)
            {
                copy[i] = values[i];
            }

            return copy;
        }
    }

    internal static class LocalMatchStateCodec
    {
        private const int Magic = 0x4D415443; // MATC
        private const int EnvelopeVersion = 1;
        private const byte CarriedTileMarksTrailerTag = 0x54; // 'T'
        private const byte SeatCharactersTrailerTag = 0x43; // 'C'
        private const byte GameRulesTrailerTag = 0x47; // 'G'
        private static readonly UTF8Encoding Utf8 = new UTF8Encoding(false, true);

        public static LocalMatchState? Load(string path)
        {
            bool primaryExists = File.Exists(path);
            string? primaryError = null;
            LocalMatchState? primary = null;
            if (primaryExists)
            {
                try
                {
                    primary = Decode(File.ReadAllBytes(path));
                }
                catch (Exception exception) when (
                    exception is InvalidDataException || exception is IOException ||
                    exception is UnauthorizedAccessException || exception is ArgumentException)
                {
                    primaryError = exception.Message;
                }
            }

            if (primary != null)
            {
                return primary;
            }

            string previous = path + ".prev";
            LocalMatchState? backup = null;
            if (File.Exists(previous))
            {
                try
                {
                    backup = Decode(File.ReadAllBytes(previous));
                }
                catch (Exception exception) when (
                    exception is InvalidDataException || exception is IOException ||
                    exception is UnauthorizedAccessException || exception is ArgumentException)
                {
                    primaryError = (primaryError ?? string.Empty) + " / prev=" + exception.Message;
                }
            }

            if (backup != null)
            {
                // A valid previous copy restores the last confirmed match state. Publish it
                // atomically through a temp file rather than using it in place.
                PublishRecovered(path, backup);
                return backup;
            }

            if (!primaryExists && !File.Exists(previous))
            {
                return null;
            }

            throw new LocalTableException(
                LocalTableErrorKind.CorruptState,
                "The match state and its previous copy are both unreadable: " + primaryError);
        }

        public static void Save(string path, LocalMatchState state, int expectedVersion)
        {
            LocalMatchState? current = File.Exists(path) ? Load(path) : null;
            if (current != null && current.Version != expectedVersion)
            {
                throw new LocalTableException(
                    LocalTableErrorKind.LeaseConflict,
                    "The match state advanced concurrently; refusing to overwrite it.");
            }

            SaveInternal(path, state, expectedVersion);
        }

        private static void PublishRecovered(string path, LocalMatchState state)
        {
            byte[] payload = Encode(state);
            byte[] envelope;
            using (var stream = new MemoryStream())
            using (var writer = new BinaryWriter(stream, Utf8, true))
            {
                writer.Write(Magic);
                writer.Write(EnvelopeVersion);
                writer.Write(payload.Length);
                writer.Write(TablePayloadSha256.Compute(payload).ToArray());
                writer.Write(payload);
                writer.Flush();
                envelope = stream.ToArray();
            }

            string tmp = path + ".tmp." + Guid.NewGuid().ToString("N");
            string quarantine = path + ".corrupt." + Guid.NewGuid().ToString("N");
            using (var stream = new FileStream(tmp, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                stream.Write(envelope, 0, envelope.Length);
                stream.Flush(true);
            }

            bool moved = false;
            try
            {
                if (File.Exists(path))
                {
                    File.Move(path, quarantine);
                    moved = true;
                }

                File.Move(tmp, path);
                if (moved)
                {
                    File.Delete(quarantine);
                }
            }
            catch
            {
                if (!File.Exists(path) && moved && File.Exists(quarantine))
                {
                    try
                    {
                        File.Move(quarantine, path);
                    }
                    catch
                    {
                    }
                }

                try
                {
                    if (File.Exists(tmp))
                    {
                        File.Delete(tmp);
                    }
                }
                catch
                {
                }

                throw new LocalTableException(
                    LocalTableErrorKind.Unavailable,
                    "The verified previous match state could not be published.");
            }
        }

        private static void SaveInternal(string path, LocalMatchState state, int? expectedVersion)
        {
            byte[] payload = Encode(state);
            byte[] envelope;
            using (var stream = new MemoryStream())
            using (var writer = new BinaryWriter(stream, Utf8, true))
            {
                writer.Write(Magic);
                writer.Write(EnvelopeVersion);
                writer.Write(payload.Length);
                writer.Write(TablePayloadSha256.Compute(payload).ToArray());
                writer.Write(payload);
                writer.Flush();
                envelope = stream.ToArray();
            }

            string tmp = path + ".tmp." + Guid.NewGuid().ToString("N");
            using (var stream = new FileStream(tmp, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                stream.Write(envelope, 0, envelope.Length);
                stream.Flush(true);
            }

            if (File.Exists(path))
            {
                File.Replace(tmp, path, path + ".prev", true);
            }
            else
            {
                File.Move(tmp, path);
                File.Copy(path, path + ".prev", true);
            }
        }

        private static byte[] Encode(LocalMatchState state)
        {
            using (var stream = new MemoryStream())
            using (var writer = new BinaryWriter(stream, Utf8, true))
            {
                writer.Write(state.MatchId);
                writer.Write(state.Version);
                writer.Write(state.Ordinal);
                writer.Write(state.CurrentRoomId);
                writer.Write(state.CurrentRoundId);
                writer.Write(state.DealerSeat);
                writer.Write(state.RoundWind);
                writer.Write(state.RoundNumber);
                writer.Write(state.Honba);
                writer.Write(state.RiichiSticks);
                WriteScores(writer, state.Scores);
                WriteScores(writer, state.FinalScores);
                writer.Write(state.Finished);
                writer.Write(state.FinishReason ?? string.Empty);
                writer.Write(state.Rankings.Count);
                for (int i = 0; i < state.Rankings.Count; i++)
                {
                    writer.Write(state.Rankings[i].Rank);
                    writer.Write(state.Rankings[i].Seat);
                    writer.Write(state.Rankings[i].Score);
                }

                writer.Write(state.Records.Count);
                for (int i = 0; i < state.Records.Count; i++)
                {
                    LocalMatchRoundRecord record = state.Records[i];
                    writer.Write(record.RoundId);
                    writer.Write(record.ResultId);
                    writer.Write((byte)record.OutcomeKind);
                    writer.Write(record.WinnerSeat);
                    writer.Write(record.LoserSeat);
                    WriteScores(writer, record.FinalScores);
                    writer.Write(record.RemainingRiichiSticks);
                }

                if (state.CarriedTileMarks != null && state.CarriedTileMarks.HasMatchData && !state.Finished)
                {
                    writer.Write(CarriedTileMarksTrailerTag);
                    TableCheatLedgerCheckpointCodec.WriteTileMarks(writer, state.CarriedTileMarks);
                }

                if (state.SeatCharacters != null)
                {
                    writer.Write(SeatCharactersTrailerTag);
                    writer.Write(state.SeatCharacters.TraitsVersion);
                    for (int seat = 0; seat < 4; seat++) writer.Write(state.SeatCharacters.ForSeat(seat));
                }

                if (state.GameRules != null)
                {
                    writer.Write(GameRulesTrailerTag);
                    writer.Write(state.GameRules.Version);
                    writer.Write((int)state.GameRules.Length);
                }

                writer.Flush();
                return stream.ToArray();
            }
        }

        private static LocalMatchState Decode(byte[] bytes)
        {
            if (bytes == null || bytes.Length < 48)
            {
                throw new InvalidDataException("The match state is truncated.");
            }

            using (var stream = new MemoryStream(bytes, false))
            using (var reader = new BinaryReader(stream, Utf8, true))
            {
                if (reader.ReadInt32() != Magic || reader.ReadInt32() != EnvelopeVersion)
                {
                    throw new InvalidDataException("The match state envelope is invalid.");
                }

                int length = reader.ReadInt32();
                if (length <= 0 || length > bytes.Length - 44)
                {
                    throw new InvalidDataException("The match state payload length is invalid.");
                }

                byte[] expected = reader.ReadBytes(32);
                byte[] payload = reader.ReadBytes(length);
                if (payload.Length != length ||
                    TablePayloadSha256.Compute(payload).ToArray().AsSpan().SequenceEqual(expected) == false)
                {
                    throw new InvalidDataException("The match state checksum does not match.");
                }

                using (var body = new MemoryStream(payload, false))
                using (var bodyReader = new BinaryReader(body, Utf8, true))
                {
                    string matchId = bodyReader.ReadString();
                    int version = bodyReader.ReadInt32();
                    int ordinal = bodyReader.ReadInt32();
                    string roomId = bodyReader.ReadString();
                    string roundId = bodyReader.ReadString();
                    int dealer = bodyReader.ReadInt32();
                    int wind = bodyReader.ReadInt32();
                    int number = bodyReader.ReadInt32();
                    int honba = bodyReader.ReadInt32();
                    int sticks = bodyReader.ReadInt32();
                    long[] scores = ReadScores(bodyReader);
                    long[] finalScores = ReadScores(bodyReader);
                    bool finished = bodyReader.ReadBoolean();
                    string reason = bodyReader.ReadString();
                    int rankCount = bodyReader.ReadInt32();
                    var rankings = new List<RankingEntry>(rankCount);
                    for (int i = 0; i < rankCount; i++)
                    {
                        rankings.Add(new RankingEntry(
                            bodyReader.ReadInt32(),
                            bodyReader.ReadInt32(),
                            bodyReader.ReadInt64()));
                    }

                    int recordCount = bodyReader.ReadInt32();
                    var records = new List<LocalMatchRoundRecord>(recordCount);
                    for (int i = 0; i < recordCount; i++)
                    {
                        string recordRound = bodyReader.ReadString();
                        string resultId = bodyReader.ReadString();
                        var kind = (RoundOutcomeKind)bodyReader.ReadByte();
                        int winner = bodyReader.ReadInt32();
                        int loser = bodyReader.ReadInt32();
                        long[] recordScores = ReadScores(bodyReader);
                        int recordSticks = bodyReader.ReadInt32();
                        records.Add(new LocalMatchRoundRecord(
                            recordRound,
                            resultId,
                            kind,
                            winner,
                            loser,
                            recordScores,
                            recordSticks));
                    }

                    if (scores.Length != 4 || finalScores.Length != 0 && finalScores.Length != 4)
                    {
                        throw new InvalidDataException("The match state score cardinality is invalid.");
                    }

                    long sum = 0;
                    for (int i = 0; i < scores.Length; i++)
                    {
                        sum += scores[i];
                    }

                    long tableTotal = checked(sum + ((long)sticks * 1000L));
                    if (tableTotal != 100_000L)
                    {
                        throw new InvalidDataException("The match state scores + riichi sticks violate zero-sum conservation.");
                    }

                    TileMarkState? carriedTileMarks = null;
                    SeatCharacters? seatCharacters = null;
                    GameRuleConfig? gameRules = null;
                    bool sawMarks = false, sawCharacters = false, sawGameRules = false;
                    while (body.Position < body.Length)
                    {
                        byte trailerTag = bodyReader.ReadByte();
                        try
                        {
                            if (trailerTag == CarriedTileMarksTrailerTag && !sawMarks)
                            {
                                sawMarks = true;
                                carriedTileMarks = TableCheatLedgerCheckpointCodec.ReadTileMarks(bodyReader);
                                if (finished && carriedTileMarks.HasMatchData)
                                    throw new InvalidDataException("A finished match must not persist active tile mark groups.");
                                if (!carriedTileMarks.HasMatchData) carriedTileMarks = null;
                            }
                            else if (trailerTag == SeatCharactersTrailerTag && !sawCharacters)
                            {
                                sawCharacters = true;
                                int traitsVersion = bodyReader.ReadInt32();
                                var ids = new string[4];
                                for (int seat = 0; seat < 4; seat++) ids[seat] = bodyReader.ReadString();
                                seatCharacters = new SeatCharacters(ids, traitsVersion);
                            }
                            else if (trailerTag == GameRulesTrailerTag && !sawGameRules)
                            {
                                sawGameRules = true;
                                int ruleVersion = bodyReader.ReadInt32();
                                int lengthCode = bodyReader.ReadInt32();
                                // MatchLength is byte-backed. Reject overflows before narrowing, e.g. 256 -> 0.
                                if ((uint)lengthCode > byte.MaxValue)
                                    throw new InvalidDataException("Invalid saved match length.");
                                gameRules = GameRuleConfig.Restore(ruleVersion, (MatchLength)lengthCode);
                            }
                            else throw new InvalidDataException("The match state trailer is invalid or duplicated.");
                        }
                        catch (ArgumentException ex)
                        {
                            throw new InvalidDataException("The match state trailer payload is invalid.", ex);
                        }
                    }

                    if (seatCharacters != null && carriedTileMarks != null &&
                        (seatCharacters.SnailSeatMask != carriedTileMarks.SnailSeatMask ||
                         seatCharacters.SkunkSeatMask != carriedTileMarks.SkunkSeatMask ||
                         seatCharacters.OwlSeatMask != carriedTileMarks.OwlSeatMask))
                        throw new InvalidDataException("The match characters do not match the carried tile marks.");

                    var state = new LocalMatchState();
                    state.Restore(
                        matchId,
                        version,
                        ordinal,
                        roomId,
                        roundId,
                        dealer,
                        wind,
                        number,
                        honba,
                        sticks,
                        scores,
                        finalScores,
                        finished,
                        reason,
                        rankings,
                        records,
                        carriedTileMarks,
                        seatCharacters,
                        gameRules);
                    return state;
                }
            }
        }

        private static void WriteScores(BinaryWriter writer, IReadOnlyList<long> scores)
        {
            writer.Write(scores.Count);
            for (int i = 0; i < scores.Count; i++)
            {
                writer.Write(scores[i]);
            }
        }

        private static long[] ReadScores(BinaryReader reader)
        {
            int count = reader.ReadInt32();
            if (count < 0 || count > 4)
            {
                throw new InvalidDataException("The match score count is invalid.");
            }

            var values = new long[count];
            for (int i = 0; i < count; i++)
            {
                values[i] = reader.ReadInt64();
            }

            return values;
        }
    }
}
