using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Mahjong.Ai;
using Mahjong.Client;
using Mahjong.Contracts;
using Mahjong.Domain;
using Mahjong.Domain.Cheat;
using Mahjong.TableRuntime;

namespace Mahjong.LocalHost
{
    /// <summary>Match-level local host options. Each round still uses its own durable room.</summary>
    public sealed class LocalMatchHostOptions
    {
        public string SaveDirectory { get; set; } = string.Empty;
        public string MatchId { get; set; } = string.Empty;
        public int RulesetVersion { get; set; } = 1;
        public string OwnerInstanceId { get; set; } = Guid.NewGuid().ToString("N");
        public TimeSpan LeaseDuration { get; set; } = TimeSpan.FromMinutes(10);
        public LocalHostEnvironment? Environment { get; set; }

        public MatchRuleConfig? Rules { get; set; }

        /// <summary>Seat plan for every new round; all-computer is supported for automation.</summary>
        public LocalTableSeatPlan SeatPlan { get; set; } = LocalTableSeatPlan.SingleHumanSeatZero;

        public string PlayerCharacterId { get; set; } = PlayerCharacterIds.Player;

        public IReadOnlyList<string>? CharacterIds { get; set; }

        public IReadOnlyList<int>? CharacterTraitsVersions { get; set; }

        public LocalAiOptions Ai { get; set; } = new LocalAiOptions();

        public ILocalAiDecisionObserver? AiDecisionObserver { get; set; }

        public ILocalAiDatasetObserver? AiDatasetObserver { get; set; }

        public IReadOnlyList<bool>? AiDatasetAuthorizedSeats { get; set; }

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
            LocalCharacterConfig.Validate(PlayerCharacterId, CharacterIds, CharacterTraitsVersions);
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

        internal string[] ResolveCharacterIds() =>
            LocalCharacterConfig.ResolveCharacterIds(PlayerCharacterId, CharacterIds);

        internal int[] ResolveCharacterTraitsVersions() =>
            LocalCharacterConfig.ResolveCharacterTraitsVersions(CharacterTraitsVersions);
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
            : this(
                matchId,
                ordinal,
                roundId,
                dealerSeat,
                roundWind,
                roundNumber,
                honba,
                scores,
                finalScores,
                riichiSticks,
                finished,
                finishReason,
                rankings,
                records,
                DefaultCharacterIds,
                DefaultCharacterTraitsVersions)
        {
        }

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
            IReadOnlyList<LocalMatchRoundRecord> records,
            IReadOnlyList<string> characterIds,
            IReadOnlyList<int> characterTraitsVersions)
            : this(
                matchId,
                ordinal,
                roundId,
                dealerSeat,
                roundWind,
                roundNumber,
                honba,
                scores,
                finalScores,
                riichiSticks,
                finished,
                finishReason,
                rankings,
                records,
                characterIds,
                characterTraitsVersions,
                seatProfiles: null)
        {
        }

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
            IReadOnlyList<LocalMatchRoundRecord> records,
            IReadOnlyList<string> characterIds,
            IReadOnlyList<int> characterTraitsVersions,
            IReadOnlyList<CharacterAiProfile>? seatProfiles)
        {
            if (characterIds == null) throw new ArgumentNullException(nameof(characterIds));
            if (characterTraitsVersions == null) throw new ArgumentNullException(nameof(characterTraitsVersions));
            if (characterIds.Count != 4 || characterTraitsVersions.Count != 4)
            {
                throw new ArgumentException("Character configuration must contain exactly 4 seats.");
            }

            if (seatProfiles != null && seatProfiles.Count != 4)
            {
                throw new ArgumentException("Seat AI profiles must contain exactly 4 seats.", nameof(seatProfiles));
            }

            var copiedIds = new string[4];
            var copiedVersions = new int[4];
            for (int seat = 0; seat < 4; seat++)
            {
                copiedIds[seat] = characterIds[seat];
                copiedVersions[seat] = characterTraitsVersions[seat];
            }

            CharacterAiProfile[]? copiedProfiles = null;
            string[] profileIds = new string[4];
            if (seatProfiles != null)
            {
                copiedProfiles = new CharacterAiProfile[4];
                for (int seat = 0; seat < 4; seat++)
                {
                    CharacterAiProfile p = seatProfiles[seat] ??
                        throw new ArgumentException("Seat AI profile cannot be null.", nameof(seatProfiles));
                    copiedProfiles[seat] = p;
                    profileIds[seat] = p.ProfileId;
                }
            }
            else
            {
                for (int seat = 0; seat < 4; seat++)
                {
                    profileIds[seat] = LocalAiProfiles.LegacyHeuristic;
                }
            }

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
            CharacterIds = Array.AsReadOnly(copiedIds);
            CharacterTraitsVersions = Array.AsReadOnly(copiedVersions);
            SeatProfiles = copiedProfiles == null ? null : Array.AsReadOnly(copiedProfiles);
            SeatProfileIds = Array.AsReadOnly(profileIds);
        }

        private static readonly IReadOnlyList<string> DefaultCharacterIds = Array.AsReadOnly(new[]
        {
            PlayerCharacterIds.Player,
            PlayerCharacterIds.Player,
            PlayerCharacterIds.Player,
            PlayerCharacterIds.Player
        });

        private static readonly IReadOnlyList<int> DefaultCharacterTraitsVersions = Array.AsReadOnly(new[]
        {
            PlayerCharacterIds.CurrentTraitsVersion,
            PlayerCharacterIds.CurrentTraitsVersion,
            PlayerCharacterIds.CurrentTraitsVersion,
            PlayerCharacterIds.CurrentTraitsVersion
        });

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
        public IReadOnlyList<string> CharacterIds { get; }
        public IReadOnlyList<int> CharacterTraitsVersions { get; }
        public IReadOnlyList<CharacterAiProfile>? SeatProfiles { get; }
        public IReadOnlyList<string> SeatProfileIds { get; }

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
        private string? _ticket;
        private bool _disposed;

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
                LocalMatchState state = loaded ?? LocalMatchState.Create(
                    options.MatchId,
                    options.ResolveCharacterIds(),
                    options.ResolveCharacterTraitsVersions(),
                    options.Ai.SeatProfiles);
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
            lock (_gate)
            {
                ThrowIfDisposed();
                state = _state;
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
            LocalAiOptions roundAi = _options.Ai.Clone();
            if (state.SeatProfiles != null)
            {
                roundAi.SeatProfiles = LocalMatchState.CopyProfiles(state.SeatProfiles);
            }

            var roundOptions = new LocalTableHostOptions
            {
                SaveDirectory = root,
                RoomId = state.CurrentRoomId,
                RulesetVersion = _options.RulesetVersion,
                OwnerInstanceId = _options.OwnerInstanceId,
                LeaseDuration = _options.LeaseDuration,
                Environment = _options.Environment,
                SeatPlan = _options.SeatPlan,
                PlayerCharacterId = state.CharacterIds[0],
                CharacterIds = Array.AsReadOnly(LocalMatchState.CopyStrings(state.CharacterIds)),
                CharacterTraitsVersions = Array.AsReadOnly(LocalMatchState.CopyInts(state.CharacterTraitsVersions)),
                Ai = roundAi,
                AiDecisionObserver = _options.AiDecisionObserver,
                AiDatasetObserver = _options.AiDatasetObserver,
                AiDatasetAuthorizedSeats = _options.AiDatasetAuthorizedSeats
            };
            RoundStateMachine initialRound = _options.RoundFactory != null
                ? _options.RoundFactory(state, roundOptions)
                : _facts.CreateRound(
                    new LocalTableHostOptions { RoomId = state.CurrentRoomId, SaveDirectory = root },
                    state.CurrentRoundId,
                    state.DealerSeat,
                    state.RoundWind,
                    state.RoundNumber,
                    state.Honba,
                    state.Scores,
                    state.RiichiSticks);
            if (!string.Equals(initialRound.RoundId, state.CurrentRoundId, StringComparison.Ordinal))
            {
                throw new InvalidOperationException(
                    "The match round factory produced round '" + initialRound.RoundId +
                    "' but the coordinator expected '" + state.CurrentRoundId + "'.");
            }

            roundOptions.InitialRound = initialRound;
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
                _ticket = ticket;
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
                ?? throw new InvalidOperationException("The round has not reached its authoritative terminal result.");

            LocalMatchState next;
            lock (_gate)
            {
                if (!string.Equals(_state.CurrentRoundId, result.RoundId, StringComparison.Ordinal))
                {
                    throw new InvalidOperationException("The terminal round does not belong to the current match round.");
                }

                next = _state.ApplyResult(result, _options.MatchId, _options.Rules, _options.DeclareAgariYameAtFinalRound);
                LocalMatchStateCodec.Save(_statePath, next, _state.Version);
                _state = next;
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
        public string[] CharacterIds { get; private set; } = DefaultCharacterIds();
        public int[] CharacterTraitsVersions { get; private set; } = DefaultCharacterTraitsVersions();
        public CharacterAiProfile[]? SeatProfiles { get; private set; }

        public static LocalMatchState Create(
            string matchId,
            IReadOnlyList<string>? characterIds = null,
            IReadOnlyList<int>? characterTraitsVersions = null,
            IReadOnlyList<CharacterAiProfile>? seatProfiles = null)
        {
            string[] resolvedIds = LocalCharacterConfig.ResolveCharacterIds(
                PlayerCharacterIds.Player,
                characterIds);
            int[] resolvedVersions = LocalCharacterConfig.ResolveCharacterTraitsVersions(characterTraitsVersions);
            LocalCharacterConfig.Validate(resolvedIds[0], resolvedIds, resolvedVersions);

            var state = new LocalMatchState
            {
                MatchId = matchId,
                Version = 1,
                Ordinal = 1,
                DealerSeat = 0,
                RoundWind = 1,
                RoundNumber = 0,
                Honba = 0,
                RiichiSticks = 0,
                Scores = new long[] { 25_000L, 25_000L, 25_000L, 25_000L },
                CharacterIds = resolvedIds,
                CharacterTraitsVersions = resolvedVersions,
                SeatProfiles = seatProfiles == null ? null : CopyProfiles(seatProfiles)
            };
            state.CurrentRoomId = matchId + "-r1";
            state.CurrentRoundId = matchId + "-r1";
            return state;
        }

        public LocalMatchState ApplyResult(
            RoundResult result,
            string matchId,
            MatchRuleConfig? rules,
            bool declareAgariYameAtFinalRound)
        {
            if (Finished)
            {
                throw new InvalidOperationException("The match is already finished.");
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
                Records = records,
                CharacterIds = CopyStrings(CharacterIds),
                CharacterTraitsVersions = CopyInts(CharacterTraitsVersions),
                SeatProfiles = SeatProfiles == null ? null : CopyProfiles(SeatProfiles)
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
                return state;
            }

            var finished = (ProgressionResult.MatchFinished)next;
            state.Finished = true;
            state.FinalScores = Copy(finished.FinalScores);
            state.Rankings = new List<RankingEntry>(finished.Rankings);
            state.FinishReason = finished.Reason.ToString();
            state.CurrentRoomId = string.Empty;
            state.CurrentRoundId = string.Empty;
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
                new List<LocalMatchRoundRecord>(Records),
                Array.AsReadOnly(CopyStrings(CharacterIds)),
                Array.AsReadOnly(CopyInts(CharacterTraitsVersions)),
                SeatProfiles == null ? null : Array.AsReadOnly(CopyProfiles(SeatProfiles)));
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
            List<LocalMatchRoundRecord> records) =>
            Restore(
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
                finishReason,
                rankings,
                records,
                DefaultCharacterIds(),
                DefaultCharacterTraitsVersions());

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
            string[] characterIds,
            int[] characterTraitsVersions,
            CharacterAiProfile[]? seatProfiles = null)
        {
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
            CharacterIds = CopyStrings(characterIds);
            CharacterTraitsVersions = CopyInts(characterTraitsVersions);
            SeatProfiles = seatProfiles == null ? null : CopyProfiles(seatProfiles);
        }

        internal static CharacterAiProfile[] CopyProfiles(IReadOnlyList<CharacterAiProfile> profiles)
        {
            if (profiles.Count != 4)
            {
                throw new ArgumentException("Seat profiles must contain exactly 4 entries.", nameof(profiles));
            }

            var copy = new CharacterAiProfile[4];
            for (int i = 0; i < 4; i++)
            {
                copy[i] = profiles[i] ?? throw new ArgumentException("Seat profile cannot be null.", nameof(profiles));
            }

            return copy;
        }

        private static string[] DefaultCharacterIds() => new[]
        {
            PlayerCharacterIds.Player,
            PlayerCharacterIds.Player,
            PlayerCharacterIds.Player,
            PlayerCharacterIds.Player
        };

        private static int[] DefaultCharacterTraitsVersions() => new[]
        {
            PlayerCharacterIds.CurrentTraitsVersion,
            PlayerCharacterIds.CurrentTraitsVersion,
            PlayerCharacterIds.CurrentTraitsVersion,
            PlayerCharacterIds.CurrentTraitsVersion
        };

        internal static string[] CopyStrings(IReadOnlyList<string> values)
        {
            var copy = new string[values.Count];
            for (int i = 0; i < values.Count; i++)
            {
                copy[i] = values[i];
            }

            return copy;
        }

        internal static int[] CopyInts(IReadOnlyList<int> values)
        {
            var copy = new int[values.Count];
            for (int i = 0; i < values.Count; i++)
            {
                copy[i] = values[i];
            }

            return copy;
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
        private const int LegacyEnvelopeVersion = 1;
        private const int V2EnvelopeVersion = 2;
        private const int EnvelopeVersion = 3;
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

                for (int seat = 0; seat < 4; seat++)
                {
                    writer.Write(state.CharacterIds[seat]);
                    writer.Write(state.CharacterTraitsVersions[seat]);
                }

                bool hasSeatProfiles = state.SeatProfiles != null;
                writer.Write(hasSeatProfiles);
                if (hasSeatProfiles)
                {
                    for (int seat = 0; seat < 4; seat++)
                    {
                        WriteProfile(writer, state.SeatProfiles![seat]);
                    }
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

            try
            {
                using (var stream = new MemoryStream(bytes, false))
                using (var reader = new BinaryReader(stream, Utf8, true))
                {
                    int magic = reader.ReadInt32();
                    int envelopeVersion = reader.ReadInt32();
                    if (magic != Magic ||
                        (envelopeVersion != LegacyEnvelopeVersion &&
                         envelopeVersion != V2EnvelopeVersion &&
                         envelopeVersion != EnvelopeVersion))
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
                    if (stream.Position != bytes.Length)
                    {
                        throw new InvalidDataException("The match state envelope has trailing bytes.");
                    }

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

                        string[] characterIds;
                        int[] characterTraitsVersions;
                        CharacterAiProfile[]? seatProfiles = null;
                        if (envelopeVersion == LegacyEnvelopeVersion)
                        {
                            if (body.Position != payload.Length)
                            {
                                throw new InvalidDataException("The legacy match state payload has trailing bytes.");
                            }

                            characterIds = new[]
                            {
                                PlayerCharacterIds.Player,
                                PlayerCharacterIds.Player,
                                PlayerCharacterIds.Player,
                                PlayerCharacterIds.Player
                            };
                            characterTraitsVersions = new[]
                            {
                                PlayerCharacterIds.CurrentTraitsVersion,
                                PlayerCharacterIds.CurrentTraitsVersion,
                                PlayerCharacterIds.CurrentTraitsVersion,
                                PlayerCharacterIds.CurrentTraitsVersion
                            };
                        }
                        else
                        {
                            characterIds = new string[4];
                            characterTraitsVersions = new int[4];
                            for (int seat = 0; seat < 4; seat++)
                            {
                                characterIds[seat] = bodyReader.ReadString();
                                characterTraitsVersions[seat] = bodyReader.ReadInt32();
                            }

                            if (envelopeVersion == EnvelopeVersion)
                            {
                                bool hasSeatProfiles = bodyReader.ReadBoolean();
                                if (hasSeatProfiles)
                                {
                                    seatProfiles = new CharacterAiProfile[4];
                                    for (int seat = 0; seat < 4; seat++)
                                    {
                                        seatProfiles[seat] = ReadProfile(bodyReader);
                                    }
                                }
                            }

                            if (body.Position != payload.Length)
                            {
                                throw new InvalidDataException("The match state payload has trailing bytes.");
                            }

                            for (int seat = 0; seat < 4; seat++)
                            {
                                if (!PlayerCharacterIds.IsSupported(characterIds[seat]) ||
                                    characterTraitsVersions[seat] != PlayerCharacterIds.CurrentTraitsVersion)
                                {
                                    throw new InvalidDataException(
                                        "The match state character identity or traits version is invalid.");
                                }
                            }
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
                            characterIds,
                            characterTraitsVersions,
                            seatProfiles);
                        return state;
                    }
                }
            }
            catch (InvalidDataException)
            {
                throw;
            }
            catch (IOException exception)
            {
                throw new InvalidDataException("The match state is truncated or malformed.", exception);
            }
            catch (FormatException exception)
            {
                throw new InvalidDataException("The match state is truncated or malformed.", exception);
            }
            catch (ArgumentException exception)
            {
                throw new InvalidDataException("The match state is truncated or malformed.", exception);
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

        private static void WriteProfile(BinaryWriter writer, CharacterAiProfile profile)
        {
            writer.Write(profile.ProfileId);
            WriteNullableString(writer, profile.StrategyId);
            WriteNullableString(writer, profile.ModelVersion);
            WriteNullableString(writer, profile.FallbackStrategyId);
            writer.Write(profile.Seed.HasValue);
            if (profile.Seed.HasValue)
            {
                writer.Write(profile.Seed.Value);
            }

            writer.Write(profile.Style.Aggression);
            writer.Write(profile.Style.MeldTendency);
            writer.Write(profile.Style.FlushTendency);
            writer.Write(profile.Style.Defense);
            writer.Write(profile.Style.CheatAggression);

            AiCheatPolicy p = profile.CheatPolicy;
            writer.Write(p.Enabled);
            writer.Write(p.MaxSpendPerRound);
            writer.Write(p.ReservePoints);
            writer.Write(p.RiskTolerance);
            writer.Write(p.CandidateLimit);
            writer.Write(p.TakeoverMaySpend);
            writer.Write(p.CapabilityToggles.Count);
            foreach (KeyValuePair<string, bool> toggle in p.CapabilityToggles)
            {
                writer.Write(toggle.Key);
                writer.Write(toggle.Value);
            }
        }

        private static CharacterAiProfile ReadProfile(BinaryReader reader)
        {
            string profileId = reader.ReadString();
            string? strategyId = ReadNullableString(reader);
            string? modelVersion = ReadNullableString(reader);
            string? fallbackStrategyId = ReadNullableString(reader);
            ulong? seed = reader.ReadBoolean() ? reader.ReadUInt64() : (ulong?)null;

            double agg = reader.ReadDouble();
            double meld = reader.ReadDouble();
            double flush = reader.ReadDouble();
            double def = reader.ReadDouble();
            double cheatAgg = reader.ReadDouble();
            var style = new CharacterStyle(agg, meld, flush, def, cheatAgg);

            bool enabled = reader.ReadBoolean();
            int maxSpend = reader.ReadInt32();
            int reserve = reader.ReadInt32();
            double risk = reader.ReadDouble();
            int candLimit = reader.ReadInt32();
            bool takeoverMaySpend = reader.ReadBoolean();
            int toggleCount = reader.ReadInt32();
            if (toggleCount < 0 || toggleCount > 64)
            {
                throw new InvalidDataException("The match state profile toggle count is invalid.");
            }

            var toggles = new Dictionary<string, bool>(toggleCount, StringComparer.Ordinal);
            for (int i = 0; i < toggleCount; i++)
            {
                string key = reader.ReadString();
                bool value = reader.ReadBoolean();
                toggles.Add(key, value);
            }

            var policy = new AiCheatPolicy(
                enabled,
                maxSpend,
                reserve,
                risk,
                candLimit,
                takeoverMaySpend,
                toggles);
            return new CharacterAiProfile(
                profileId,
                strategyId,
                style,
                policy,
                modelVersion,
                fallbackStrategyId,
                seed);
        }

        private static void WriteNullableString(BinaryWriter writer, string? value)
        {
            writer.Write(value != null);
            if (value != null)
            {
                writer.Write(value);
            }
        }

        private static string? ReadNullableString(BinaryReader reader)
        {
            return reader.ReadBoolean() ? reader.ReadString() : null;
        }
    }
}
