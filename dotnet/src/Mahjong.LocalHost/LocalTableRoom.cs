using System;
using System.Collections.Generic;
using System.Security.Cryptography;
using System.Threading;
using System.Threading.Tasks;
using Mahjong.Client;
using Mahjong.Domain;

namespace Mahjong.LocalHost
{
    public sealed class LocalTableRoom : IAsyncDisposable
    {
        private readonly object _gate = new object();
        private readonly LocalTableHostOptions _options;
        private readonly Dictionary<string, TicketEntry> _tickets = new Dictionary<string, TicketEntry>(StringComparer.Ordinal);
        private readonly HashSet<LocalTableRuntime> _connections = new HashSet<LocalTableRuntime>();
        private readonly HashSet<int> _reservedSeats = new HashSet<int>();
        // True while the current controller for a seat is a human kind. This is seeded
        // from the fresh SeatPlan or, for a cold recovery, from the persisted control
        // checkpoint. It is a runtime predicate only; SeatPlan itself never gates Tick.
        private readonly bool[] _humanControlledSeats = new bool[4];
        private int _spectatorReservations;
        private int _spectatorSequence;
        private int _retiredTicketCount;
        private bool _disposed;
        private bool _controlInitialized;
        private bool _phaseStarted;
        private LocalTableRuntime? _authority;

        private sealed class TicketEntry
        {
            public TicketEntry(LocalTableConnectionTicket ticket, long expiresAtMs)
            {
                Ticket = ticket;
                ExpiresAtMs = expiresAtMs;
                State = LocalTicketState.Issued;
            }
            public LocalTableConnectionTicket Ticket { get; }
            public long ExpiresAtMs { get; }
            public LocalTicketState State { get; set; }
        }

        private LocalTableRoom(LocalTableHostOptions options)
        {
            _options = options;
        }

        public string RoomId => _options.RoomId;
        public string SaveDirectory => LocalTableHostPaths.ResolveSaveDirectory(_options.SaveDirectory);
        public LocalTableSeatPlan SeatPlan => _options.SeatPlan;
        internal LocalTableRuntime? AuthorityForTest => _authority;

        /// <summary>Separates the public stick award from authoritative win-stage seat deltas.</summary>
        public static long? GetWinStickAward(int winnerSeat, IReadOnlyList<long> settlementDeltas)
        {
            if (winnerSeat < 0 || winnerSeat > 3 || settlementDeltas == null || settlementDeltas.Count != 4)
                return null;
            long sum = 0;
            try
            {
                for (int seat = 0; seat < 4; seat++)
                {
                    long delta = settlementDeltas[seat];
                    if ((seat == winnerSeat && delta < 0) || (seat != winnerSeat && delta > 0)) return null;
                    sum = checked(sum + delta);
                }
            }
            catch (OverflowException) { return null; }
            return sum >= 0 && sum % 1000 == 0 ? sum : (long?)null;
        }

        // Only the committed display amounts and codes cross the local UI boundary.
        // In particular no indicator IDs, ura hits, hand identities or candidate decompositions.
        public bool TryGetTerminalYaku(string roundId, int winner,
            out IReadOnlyList<(string Code, int Han)> lines, out int han, out string cap)
        {
            lines = Array.Empty<(string, int)>();
            han = 0;
            cap = string.Empty;
            var result = _authority?.CurrentRoundResult;
            var calculation = _authority?.CurrentSettlementCalculation;
            if (result == null || calculation?.Breakdown == null || string.IsNullOrEmpty(roundId) ||
                result.RoundId != roundId || calculation.SourceRoundId != roundId ||
                calculation.ResultId != result.ResultId || winner < 0 || winner > 3 ||
                calculation.WinnerSeat != winner) return false;

            var detail = calculation.Breakdown;
            var items = new List<(string, int)>();
            foreach (var hit in detail.Yaku)
                if (hit.Han > 0 || hit.Yaku.IsYakuman) items.Add((hit.Code, hit.Han));
            if (detail.YakumanCount == 0)
            {
                if (detail.Dora.IndicatorCount > 0) items.Add(("DORA", detail.Dora.IndicatorCount));
                if (detail.Dora.RedCount > 0) items.Add(("AKA_DORA", detail.Dora.RedCount));
                if (detail.UraEligible && detail.Dora.UraCount > 0) items.Add(("URA_DORA", detail.Dora.UraCount));
            }
            cap = detail.Score.CapCode ?? string.Empty;
            han = detail.Score.Han;
            lines = items.AsReadOnly();
            return true;
        }

        // Faces only. Each normal face uses the first copy of its type, red fives use the fourth.
        public IReadOnlyDictionary<int, IReadOnlyList<uint>> TerminalShowdown(string roundId, int winner)
        {
            var hands = new Dictionary<int, IReadOnlyList<uint>>();
            var runtime = _authority;
            var result = runtime?.CurrentRoundResult;
            var calc = runtime?.CurrentSettlementCalculation;
            if (runtime == null || result == null || calc == null || string.IsNullOrEmpty(roundId) ||
                result.RoundId != roundId || calc.SourceRoundId != roundId || calc.ResultId != result.ResultId ||
                winner != calc.WinnerSeat || (calc.WinContext == null && calc.Outcome.Kind != RoundOutcomeKind.ExhaustiveDraw))
                return hands;

            for (int seat = 0; seat < 4; seat++)
            {
                if (calc.WinContext != null)
                {
                    if (seat != winner) continue;
                }
                else
                {
                    bool ready = false;
                    foreach (int id in calc.Outcome.TenpaiSeats) if (id == seat) ready = true;
                    if (!ready) continue;
                }
                var hand = new List<TileId>(runtime.SettledHand(seat));
                if (calc.WinContext != null) hand.Remove(calc.WinContext.WinTile);
                if (hand.Count < 1 || hand.Count > 13 || hand.Count % 3 != 1) continue;
                hand.Sort();
                hands.Add(seat, hand.ConvertAll(tile => (uint)(tile.TypeIndex * 4 + (tile.IsRedFive ? 3 : 0))).AsReadOnly());
            }
            return new System.Collections.ObjectModel.ReadOnlyDictionary<int, IReadOnlyList<uint>>(hands);
        }

        public bool TryGetTerminalResult(
            out string roundId,
            out IReadOnlyList<long> finalScores,
            out IReadOnlyList<long> totalDeltas)
        {
            Mahjong.Domain.RoundResult? result = _authority?.CurrentRoundResult;
            if (result != null && result.FinalScores.Count == 4 && result.TotalDeltas.Count == 4)
            {
                roundId = result.RoundId;
                finalScores = result.FinalScores;
                totalDeltas = result.TotalDeltas;
                return true;
            }

            roundId = string.Empty;
            finalScores = Array.Empty<long>();
            totalDeltas = Array.Empty<long>();
            return false;
        }

        /// <summary>Returns only the committed settlement-stage public seat deltas for a win.</summary>
        public bool TryGetTerminalWinPayments(string roundId, out int winnerSeat, out int loserSeat,
            out IReadOnlyList<long> settlementDeltas)
        {
            winnerSeat = -1;
            loserSeat = -1;
            settlementDeltas = Array.Empty<long>();
            Mahjong.Domain.RoundResult? result = _authority?.CurrentRoundResult;
            Mahjong.Domain.Rules.RoundSettlementCalculation? calculation = _authority?.CurrentSettlementCalculation;
            if (result == null || calculation == null || string.IsNullOrEmpty(roundId) ||
                !string.Equals(result.RoundId, roundId, StringComparison.Ordinal) ||
                !string.Equals(calculation.SourceRoundId, roundId, StringComparison.Ordinal) ||
                !string.Equals(calculation.ResultId, result.ResultId, StringComparison.Ordinal) ||
                calculation.Breakdown == null || calculation.WinnerSeat < 0 || calculation.WinnerSeat > 3 ||
                calculation.Payments.Deltas.Count != 4)
                return false;

            winnerSeat = calculation.WinnerSeat;
            loserSeat = calculation.LoserSeat;
            var copy = new long[4];
            for (int seat = 0; seat < copy.Length; seat++) copy[seat] = calculation.Payments.Deltas[seat];
            settlementDeltas = Array.AsReadOnly(copy);
            return true;
        }

        public static async ValueTask<LocalTableRoom> OpenAsync(
            LocalTableHostOptions options,
            CancellationToken cancellationToken = default)
        {
            if (options == null) throw new ArgumentNullException(nameof(options));
            options.Validate();
            cancellationToken.ThrowIfCancellationRequested();
            var room = new LocalTableRoom(options);
            room._authority = await LocalTableRuntime.OpenRoomAuthorityAsync(options, room, cancellationToken).ConfigureAwait(false);
            return room;
        }

        public LocalTableConnectionTicket CreatePlayerTicket(int seatId)
        {
            if (seatId < 0 || seatId > 3 || !_options.SeatPlan.Contains(seatId))
                throw new LocalTableException(LocalTableErrorKind.InvalidOptions, "The requested seat is not a human seat in this room.");
            lock (_gate)
            {
                ThrowIfDisposed();
                PruneExpired();
                if (_reservedSeats.Contains(seatId))
                    throw new LocalTableException(LocalTableErrorKind.InvalidOptions, "The player seat already has an issued or attached ticket.");
                LocalTableConnectionTicket ticket = NewTicket(LocalViewerRole.Player, seatId,
                    "local-" + _options.RoomId + "-seat" + seatId);
                _reservedSeats.Add(seatId);
                _tickets.Add(ticket.Value, new TicketEntry(ticket, NowMs() + 30_000L));
                return ticket;
            }
        }

        public LocalTableConnectionTicket CreateSpectatorTicket()
        {
            lock (_gate)
            {
                ThrowIfDisposed();
                PruneExpired();
                if (!_options.AllowSpectators || _spectatorReservations >= _options.MaxSpectators)
                    throw new LocalTableException(LocalTableErrorKind.InvalidOptions, "Spectator admission is closed or full.");
                int ordinal = ++_spectatorSequence;
                LocalTableConnectionTicket ticket = NewTicket(LocalViewerRole.Spectator, -1,
                    "local-" + _options.RoomId + "-spectator-" + ordinal.ToString(System.Globalization.CultureInfo.InvariantCulture));
                _spectatorReservations++;
                _tickets.Add(ticket.Value, new TicketEntry(ticket, NowMs() + 30_000L));
                return ticket;
            }
        }

        public ValueTask<ITableChannel> ConnectAsync(
            LocalTableConnectionTicket ticket,
            CancellationToken cancellationToken = default)
        {
            if (ticket == null) throw new ArgumentNullException(nameof(ticket));
            cancellationToken.ThrowIfCancellationRequested();
            lock (_gate)
            {
                ThrowIfDisposed();
                PruneExpired();
                if (!_tickets.TryGetValue(ticket.Value, out TicketEntry? entry) ||
                    !ReferenceEquals(entry.Ticket, ticket) || entry.State != LocalTicketState.Issued)
                    throw new LocalTableException(LocalTableErrorKind.InvalidOptions, "Ticket is unknown, expired, reserved or consumed.");
                entry.State = LocalTicketState.Reserved;
                return new ValueTask<ITableChannel>(new LocalTableChannel(_options, this, ticket));
            }
        }

        internal async ValueTask<LocalTableRuntime> AttachAsync(LocalTableConnectionTicket ticket, CancellationToken cancellationToken)
        {
            LocalTableRuntime authority;
            TicketEntry entry;
            lock (_gate)
            {
                ThrowIfDisposed();
                if (!_tickets.TryGetValue(ticket.Value, out entry!) || !ReferenceEquals(entry.Ticket, ticket) ||
                    entry.State != LocalTicketState.Reserved || entry.ExpiresAtMs <= NowMs())
                {
                    if (_tickets.TryGetValue(ticket.Value, out TicketEntry? expired) &&
                        ReferenceEquals(expired.Ticket, ticket) &&
                        expired.State == LocalTicketState.Reserved)
                        RetireTicket(expired, LocalTicketState.Expired);
                    throw new LocalTableException(LocalTableErrorKind.Unavailable, "Ticket reservation is no longer valid.");
                }
                authority = _authority ?? throw new LocalTableException(LocalTableErrorKind.Unavailable, "Room authority is closed.");
            }

            cancellationToken.ThrowIfCancellationRequested();
            LocalTableRuntime connection = authority.CreateConnection(ticket, this);
            bool failed;
            lock (_gate)
            {
                failed = _disposed || entry.State != LocalTicketState.Reserved;
                if (!failed)
                {
                    entry.State = LocalTicketState.Attached;
                    _connections.Add(connection);
                }
                else if (entry.State == LocalTicketState.Reserved)
                {
                    // Another close/cancel already retired this reservation. Never turn the
                    // successful winner's Attached state into Failed, and never resurrect a
                    // retired ticket: the connection created above is discarded.
                    RetireTicket(entry, LocalTicketState.Failed);
                }
            }
            if (failed)
            {
                await connection.DisposeAsync().ConfigureAwait(false);
                throw new LocalTableException(LocalTableErrorKind.Unavailable, "Ticket attach lost a concurrent close race.");
            }
            return connection;
        }

        internal void Detach(LocalTableRuntime connection)
        {
            lock (_gate)
            {
                if (!_connections.Remove(connection)) return;
                TicketEntry? detached = null;
                foreach (TicketEntry entry in _tickets.Values)
                {
                    if (entry.State == LocalTicketState.Attached &&
                        string.Equals(entry.Ticket.Value, connection.TicketValueForRoom, StringComparison.Ordinal))
                    {
                        detached = entry;
                        break;
                    }
                }
                if (detached != null) RetireTicket(detached, LocalTicketState.Detached);
            }
        }

        internal void CancelReserved(LocalTableConnectionTicket ticket)
        {
            lock (_gate)
            {
                if (_tickets.TryGetValue(ticket.Value, out TicketEntry? entry) &&
                    ReferenceEquals(entry.Ticket, ticket) && entry.State == LocalTicketState.Reserved)
                    RetireTicket(entry, LocalTicketState.Failed);
            }
        }

        internal bool CanOpenHumanDecision(int seat)
        {
            lock (_gate) return HasLivePlayer(seat);
        }

        /// <summary>
        /// Seeds the per-seat human-controller predicate. Fresh rooms pass the SeatPlan
        /// controllers; a recovered room passes the persisted checkpoint controllers so a
        /// newer SeatPlan can never silently replace the recovered control state.
        /// <paramref name="alreadyStarted"/> restores the persisted Playing phase so a
        /// recovered open decision keeps its existing deadline even without a live player.
        /// </summary>
        internal void InitializeControl(IReadOnlyList<SeatControllerKind> controllers, bool alreadyStarted)
        {
            if (controllers == null) throw new ArgumentNullException(nameof(controllers));
            if (controllers.Count != 4)
                throw new LocalTableException(LocalTableErrorKind.InvalidOptions, "A room control seed must contain exactly four seats.");
            lock (_gate)
            {
                for (int seat = 0; seat < 4; seat++)
                    _humanControlledSeats[seat] = IsHumanKind(controllers[seat]);
                _phaseStarted = alreadyStarted;
                _controlInitialized = true;
            }
        }

        internal void MarkControlChanged(int seat, bool released)
        {
            if (seat < 0 || seat > 3) return;
            lock (_gate)
            {
                _humanControlledSeats[seat] = !released;
            }
        }

        internal int RetainedTicketCountForTest
        {
            get { lock (_gate) return _tickets.Count; }
        }

        internal int RetiredTicketCountForTest
        {
            get { lock (_gate) return _retiredTicketCount; }
        }

        internal bool CanTickAuthority
        {
            get
            {
                lock (_gate)
                {
                    if (_disposed || !_controlInitialized) return false;
                    if (!_phaseStarted)
                    {
                        // AwaitingSeats: every seat whose *current* controller is a human
                        // kind needs a live player binding; released/automated seats do not.
                        // Spectator bindings never count.
                        for (int seat = 0; seat < 4; seat++)
                        {
                            if (_humanControlledSeats[seat] && !HasLivePlayer(seat)) return false;
                        }
                        _phaseStarted = true;
                    }
                    return _authority != null;
                }
            }
        }

        private bool HasLivePlayer(int seat)
        {
            foreach (LocalTableRuntime connection in _connections)
            {
                if (connection.RoleForRoom == LocalViewerRole.Player &&
                    connection.SeatIdForRoom == seat &&
                    connection.IsSessionOpenForRoom)
                    return true;
            }
            return false;
        }

        private static bool IsHumanKind(SeatControllerKind kind) =>
            kind == SeatControllerKind.LocalHuman || kind == SeatControllerKind.RemoteHuman;

        public async ValueTask DisposeAsync()
        {
            LocalTableRuntime[] connections;
            LocalTableRuntime? authority;
            lock (_gate)
            {
                if (_disposed) return;
                _disposed = true;
                connections = new LocalTableRuntime[_connections.Count];
                _connections.CopyTo(connections);
                _connections.Clear();
                authority = _authority;
                _authority = null;
                foreach (TicketEntry ticket in _tickets.Values)
                {
                    ticket.State = LocalTicketState.Failed;
                    ReleaseReservation(ticket.Ticket);
                }
                _tickets.Clear();
            }
            for (int i = 0; i < connections.Length; i++) await connections[i].DisposeAsync().ConfigureAwait(false);
            if (authority != null) await authority.DisposeAuthorityAsync().ConfigureAwait(false);
        }

        private LocalTableConnectionTicket NewTicket(LocalViewerRole role, int seat, string account)
        {
            byte[] bytes = new byte[32];
            using (RandomNumberGenerator rng = RandomNumberGenerator.Create()) rng.GetBytes(bytes);
            string value = Convert.ToBase64String(bytes).TrimEnd('=').Replace('+', '-').Replace('/', '_');
            Array.Clear(bytes, 0, bytes.Length);
            return new LocalTableConnectionTicket(value, role, seat, account);
        }

        private void PruneExpired()
        {
            long now = NowMs();
            var expired = new List<TicketEntry>();
            foreach (TicketEntry entry in _tickets.Values)
                if ((entry.State == LocalTicketState.Issued || entry.State == LocalTicketState.Reserved) && entry.ExpiresAtMs <= now) expired.Add(entry);
            for (int i = 0; i < expired.Count; i++) RetireTicket(expired[i], LocalTicketState.Expired);
        }

        /// <summary>
        /// Moves a ticket to a terminal state, releases its seat/spectator reservation and
        /// removes it from the live registry. Retired ticket values are never retained and can
        /// never be replayed: a later Connect/Attach sees an unknown ticket and is rejected.
        /// This keeps repeated issue/attach/detach cycles memory-bounded.
        /// </summary>
        private void RetireTicket(TicketEntry entry, LocalTicketState state)
        {
            if (entry.State == LocalTicketState.Detached ||
                entry.State == LocalTicketState.Failed ||
                entry.State == LocalTicketState.Expired)
                return;
            entry.State = state;
            ReleaseReservation(entry.Ticket);
            _tickets.Remove(entry.Ticket.Value);
            if (_retiredTicketCount < int.MaxValue) _retiredTicketCount++;
        }

        private void ReleaseReservation(LocalTableConnectionTicket ticket)
        {
            if (ticket.Role == LocalViewerRole.Player) _reservedSeats.Remove(ticket.SeatId);
            else if (_spectatorReservations > 0) _spectatorReservations--;
        }

        private long NowMs() => _options.Environment?.ResolveClock().UtcNowMs ?? DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();

        private void ThrowIfDisposed()
        {
            if (_disposed) throw new LocalTableException(LocalTableErrorKind.Unavailable, "Room is closed.");
        }
    }
}
