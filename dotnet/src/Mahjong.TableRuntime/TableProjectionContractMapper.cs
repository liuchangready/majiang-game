using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using Mahjong.Contracts;

namespace Mahjong.TableRuntime
{
    /// <summary>
    /// Explicit monotonic time context for turning an absolute offer deadline into a relative
    /// remaining duration. The mapper never reads a system clock; an actor/port must supply this
    /// value. Absolute monotonic values are never sent on the wire.
    /// </summary>
    public sealed class TableProjectionTimeContext
    {
        public TableProjectionTimeContext(
            long monotonicNowMs,
            long? utcNowMs = null,
            string? currentBootId = null)
        {
            if (monotonicNowMs < 0)
            {
                throw new ArgumentOutOfRangeException(nameof(monotonicNowMs), monotonicNowMs, "A monotonic time cannot be negative.");
            }

            long utc = utcNowMs ?? monotonicNowMs;
            if (utc < 0)
            {
                throw new ArgumentOutOfRangeException(nameof(utcNowMs), utc, "A UTC time cannot be negative.");
            }

            MonotonicNowMs = monotonicNowMs;
            UtcNowMs = utc;
            CurrentBootId = currentBootId ?? string.Empty;
        }

        public long MonotonicNowMs { get; }

        public long UtcNowMs { get; }

        public string CurrentBootId { get; }
    }

    /// <summary>
    /// A public, identity-free closed-kan fact. The public Contracts view intentionally omits a
    /// closed kan from its meld list; this explicit input supplies only the count so the wire can
    /// account for the meld without exposing the four physical tiles.
    /// </summary>
    public sealed class TablePublicConcealedMeldFact
    {
        public TablePublicConcealedMeldFact(int seat, uint tileCount = 4)
        {
            TableProjectionCopy.Seat(seat, nameof(seat));
            if (tileCount != 4)
            {
                throw new ArgumentOutOfRangeException(nameof(tileCount), tileCount, "A closed kan occupies exactly four tiles.");
            }

            Seat = seat;
            TileCount = tileCount;
        }

        public int Seat { get; }

        public uint TileCount { get; }
    }

    /// <summary>
    /// Facts that the P3.2a typed event does not carry. They are explicit inputs from the
    /// authoritative actor/domain-event port. A missing required fact is a mapping rejection,
    /// never a zero/empty default.
    /// </summary>
    public sealed class TableProjectionEventFacts
    {
        public TableProjectionEventFacts(
            uint? turnNumber = null,
            uint? wallSize = null,
            uint? wallRemaining = null,
            MeldView? meld = null,
            int? fromSeat = null,
            bool? riichiDiscard = null,
            bool? tsumogiri = null,
            uint? discardTileId = null,
            bool? doubleRiichi = null,
            int? loserSeat = null,
            IReadOnlyList<YakuView>? yaku = null,
            uint? han = null,
            uint? fu = null,
            long? score = null,
            ScoreBreakdownView? breakdown = null,
            IReadOnlyList<int>? tenpaiPlayers = null,
            IReadOnlyList<PaymentView>? payments = null,
            IReadOnlyList<ScoreView>? newScores = null,
            IReadOnlyList<ScoreView>? finalScores = null,
            int? winnerSeat = null,
            uint? roundWind = null,
            uint? roundNumber = null,
            string? offerId = null,
            bool? keptFirst = null,
            uint? resultTileId = null,
            ProjectionBeamSwapResolution? beamSwapResolution = null,
            uint? handTileId = null,
            uint? targetSlot = null)
        {
            TurnNumber = turnNumber;
            WallSize = wallSize;
            WallRemaining = wallRemaining;
            Meld = meld;
            FromSeat = fromSeat;
            RiichiDiscard = riichiDiscard;
            Tsumogiri = tsumogiri;
            DiscardTileId = discardTileId;
            DoubleRiichi = doubleRiichi;
            LoserSeat = loserSeat;
            Yaku = yaku;
            Han = han;
            Fu = fu;
            Score = score;
            Breakdown = breakdown;
            TenpaiPlayers = tenpaiPlayers;
            Payments = payments;
            NewScores = newScores;
            FinalScores = finalScores;
            WinnerSeat = winnerSeat;
            RoundWind = roundWind;
            RoundNumber = roundNumber;
            OfferId = offerId;
            KeptFirst = keptFirst;
            ResultTileId = resultTileId;
            BeamSwapResolution = beamSwapResolution;
            HandTileId = handTileId;
            TargetSlot = targetSlot;
        }

        public uint? TurnNumber { get; }

        public uint? WallSize { get; }

        public uint? WallRemaining { get; }

        public MeldView? Meld { get; }

        public int? FromSeat { get; }

        public bool? RiichiDiscard { get; }

        public bool? Tsumogiri { get; }

        public uint? DiscardTileId { get; }

        public bool? DoubleRiichi { get; }

        public int? LoserSeat { get; }

        public IReadOnlyList<YakuView>? Yaku { get; }

        public uint? Han { get; }

        public uint? Fu { get; }

        public long? Score { get; }

        public ScoreBreakdownView? Breakdown { get; }

        public IReadOnlyList<int>? TenpaiPlayers { get; }

        public IReadOnlyList<PaymentView>? Payments { get; }

        public IReadOnlyList<ScoreView>? NewScores { get; }

        public IReadOnlyList<ScoreView>? FinalScores { get; }

        public int? WinnerSeat { get; }

        public uint? RoundWind { get; }

        public uint? RoundNumber { get; }

        public string? OfferId { get; }

        public bool? KeptFirst { get; }

        public uint? ResultTileId { get; }

        public ProjectionBeamSwapResolution? BeamSwapResolution { get; }

        public uint? HandTileId { get; }

        public uint? TargetSlot { get; }

        /// <summary>
        /// Returns the same explicit facts without a meld body. The public closed-kan path uses
        /// this so a trusted owner fact cannot reintroduce the four physical identities into a
        /// spectator/other-seat payload; the mapper's redaction boundary stays unchanged.
        /// </summary>
        public TableProjectionEventFacts WithoutMeld()
        {
            return new TableProjectionEventFacts(
                TurnNumber,
                WallSize,
                WallRemaining,
                null,
                FromSeat,
                RiichiDiscard,
                Tsumogiri,
                DiscardTileId,
                DoubleRiichi,
                LoserSeat,
                Yaku,
                Han,
                Fu,
                Score,
                Breakdown,
                TenpaiPlayers,
                Payments,
                NewScores,
                FinalScores,
                WinnerSeat,
                RoundWind,
                RoundNumber,
                OfferId,
                KeptFirst,
                ResultTileId,
                BeamSwapResolution,
                HandTileId,
                TargetSlot);
        }
    }

    /// <summary>
    /// Pure P3.2a result -> Contracts mapper. It consumes only the committed projection values
    /// and explicit supplemental facts; it does not read Domain state, actors, mailboxes,
    /// streams, clocks or system time, and it does not allocate a cursor.
    /// </summary>
    public static class TableProjectionContractMapper
    {
        public static PublicSnapshotView MapPublicSnapshot(
            PublicSnapshotView source,
            IReadOnlyList<ProtocolEventRecord>? typedSettlementEvents = null,
            IReadOnlyList<TablePublicConcealedMeldFact>? concealedMeldFacts = null)
        {
            if (source == null)
            {
                throw new ArgumentNullException(nameof(source));
            }

            PublicMatchView view = RebuildPublicMatchView(
                source.View,
                typedSettlementEvents,
                concealedMeldFacts);
            return new PublicSnapshotView(
                source.SessionId,
                source.RoundId,
                source.Cursor,
                source.StateVersion,
                source.EventSeq,
                source.SessionVersion,
                source.RoundVersion,
                view);
        }

        public static PlayerSnapshotView MapPlayerSnapshot(
            PlayerSnapshotView source,
            TableOwnerPrivateView owner,
            TableProjectionTimeContext time,
            IReadOnlyList<ProtocolEventRecord>? typedSettlementEvents = null,
            IReadOnlyList<TablePublicConcealedMeldFact>? concealedMeldFacts = null,
            bool revealMarkedTileLocations = false,
            bool revealLocalWallPositions = false)
        {
            if (source == null)
            {
                throw new ArgumentNullException(nameof(source));
            }

            if (owner == null)
            {
                throw new ArgumentNullException(nameof(owner));
            }

            if (time == null)
            {
                throw new ArgumentNullException(nameof(time));
            }

            ValidateOwnerMatchesSnapshot(source, owner);
            long? runtimeOfferRemainingMs = null;
            if (source.Public.Clocks.Count == 4)
            {
                ClockView seatClock = source.Public.Clocks[source.Seat];
                if (seatClock.DecisionSeat == source.Seat)
                {
                    runtimeOfferRemainingMs = seatClock.DeadlineRemainingMs;
                }
            }

            PrivateCheatView cheat = MapOwnerCheat(
                owner.Cheat,
                time,
                source.Private.Cheat != null && source.Private.Cheat.HasPreparation,
                OwnerSelectableTileIds(owner),
                runtimeOfferRemainingMs,
                revealMarkedTileLocations);
            var ownerMelds = new List<MeldView>(owner.Melds.Count);
            for (int i = 0; i < owner.Melds.Count; i++)
            {
                TableOwnerMeldView meld = owner.Melds[i];
                ownerMelds.Add(new MeldView(meld.Type, meld.TileIds, meld.CalledTileId, meld.FromSeat));
            }

            var privateView = new PrivatePlayerView(
                owner.Seat,
                owner.ClosedTiles,
                owner.DrawnTileId,
                owner.Furiten,
                owner.DiscardHistory,
                source.Private.Decision,
                cheat,
                owner.SleeveTiles,
                ownerMelds,
                source.Private.Control,
                revealLocalWallPositions ? owner.LocalWallPositions : null);

            PublicMatchView publicView = RebuildPublicMatchView(
                source.Public,
                typedSettlementEvents,
                concealedMeldFacts);

            return new PlayerSnapshotView(
                source.SessionId,
                source.RoundId,
                source.Seat,
                source.Cursor,
                source.StateVersion,
                source.EventSeq,
                source.SessionVersion,
                source.RoundVersion,
                publicView,
                privateView);
        }

        /// <summary>
        /// Maps one already-audience-filtered P3.2a event plus the explicit missing facts to a
        /// typed Contracts record. Missing required facts throw <see cref="TableProjectionException"/>
        /// with <see cref="TableProjectionErrorCode.InvalidPayload"/>.
        /// </summary>
        public static ProtocolEventRecord MapEvent(
            TableProjectedEvent source,
            TableProjectionEventFacts? facts)
        {
            if (source == null)
            {
                throw new ArgumentNullException(nameof(source));
            }

            ProjectedEventPayload payload = BuildEventPayload(source, facts);
            return ProtocolEventRecord.KnownTyped(
                source.Type,
                source.Visibility,
                ProtocolConstants.EventSchemaVersion,
                source.EventSeq,
                source.CommandVersion,
                source.EventOrdinal,
                payload);
        }

        public static PrivateCheatView MapOwnerCheat(
            TableOwnerCheatView owner,
            TableProjectionTimeContext time,
            bool hasPreparation = false,
            IReadOnlyList<uint>? selectableTileIds = null,
            long? runtimeOfferRemainingMillis = null,
            bool revealMarkedTileLocations = false)
        {
            if (owner == null)
            {
                throw new ArgumentNullException(nameof(owner));
            }

            if (time == null)
            {
                throw new ArgumentNullException(nameof(time));
            }

            ValidateOwnerWindow(owner);
            var ledger = new List<CheatLedgerEntryView>(owner.Ledger.Count);
            for (int i = 0; i < owner.Ledger.Count; i++)
            {
                TableOwnerLedgerEntryView entry = owner.Ledger[i];
                ledger.Add(new CheatLedgerEntryView(
                    entry.EntryId,
                    entry.Amount,
                    entry.BalanceAfter,
                    entry.ReasonCode));
            }

            TileMarkView? tileMark = owner.MarkGroups.Count == 0 && (selectableTileIds == null || selectableTileIds.Count == 0)
                ? null
                : MapTileMark(owner.MarkGroups, selectableTileIds ?? Array.Empty<uint>(), owner.MarkSize, owner.IsSkunk, revealMarkedTileLocations);
            long? offerRemaining = owner.LifecycleMode == Mahjong.Domain.Cheat.CheatLifecycleMode.RuntimeArming
                ? runtimeOfferRemainingMillis
                : (long?)null;
            SleeveBloomView? immediate = owner.ImmediateOffer == null
                ? null
                : MapSleeveBloom(owner.ImmediateOffer, time, offerRemaining);
            SleeveBloomView? offTurn = owner.OffTurnOffer == null
                ? null
                : MapSleeveBloom(owner.OffTurnOffer, time);
            SleeveBloomReservationView? reservation = owner.Reservation == null
                ? null
                : new SleeveBloomReservationView(
                    owner.Reservation.OfferId,
                    owner.Reservation.TileId,
                    owner.Reservation.WindowId);
            BeamSwapView? beam = owner.BeamSwapOffer == null
                ? null
                : MapBeamSwap(owner.BeamSwapOffer, owner.MarkGroups, owner.LifecycleMode, offerRemaining);

            return new PrivateCheatView(
                owner.Balance,
                ledger,
                tileMark != null,
                immediate != null || offTurn != null || reservation != null || owner.WindowId.Length > 0,
                beam != null,
                hasPreparation,
                tileMark,
                immediate,
                offTurn,
                reservation,
                owner.WindowId,
                beam,
                null,
                (uint)owner.ArmedKind,
                checked((ulong)owner.ArmRevision),
                checked((uint)owner.CompletedDrawOrdinal),
                checked((uint)owner.NextDrawOrdinal),
                checked((uint)owner.TargetDrawOrdinal),
                owner.SkipReason,
                (uint)owner.LifecycleMode);
        }

        /// <summary>
        /// A live off-turn offer or reservation is only meaningful inside the seat's opened
        /// window. A missing/mismatched window is an explicit trusted-fact failure, not an
        /// empty string to be fabricated on the wire.
        /// </summary>
        private static void ValidateOwnerWindow(TableOwnerCheatView owner)
        {
            if (owner.OffTurnOffer != null &&
                (owner.WindowId.Length == 0 ||
                 !string.Equals(owner.OffTurnOffer.WindowId, owner.WindowId, StringComparison.Ordinal)))
            {
                throw Invalid("An off-turn sleeve offer requires the seat's opened window id.");
            }

            if (owner.Reservation != null &&
                (owner.WindowId.Length == 0 ||
                 !string.Equals(owner.Reservation.WindowId, owner.WindowId, StringComparison.Ordinal)))
            {
                throw Invalid("A sleeve reservation requires the seat's opened window id.");
            }
        }

        private static ProjectedEventPayload BuildEventPayload(
            TableProjectedEvent source,
            TableProjectionEventFacts? facts)
        {
            switch (source.Type)
            {
                case ProtocolEventType.StackingStarted:
                    return ProjectedEventPayload.StackingStarted(RequireTurn(source, facts));
                case ProtocolEventType.WallBuilt:
                    return ProjectedEventPayload.WallBuilt(
                        RequireTurn(source, facts),
                        Require(facts?.WallSize, source.Type, "wallSize"));
                case ProtocolEventType.TileDealt:
                    return ProjectedEventPayload.TileDealt(
                        RequireTurn(source, facts),
                        RequireSeat(source),
                        RequireSingleTile(source));
                case ProtocolEventType.DealingComplete:
                    return ProjectedEventPayload.DealingComplete(RequireTurn(source, facts));
                case ProtocolEventType.TileDrawn:
                    return ProjectedEventPayload.TileDrawn(
                        RequireTurn(source, facts),
                        RequireSeat(source),
                        RequireSingleTile(source),
                        Require(facts?.WallRemaining, source.Type, "wallRemaining"));
                case ProtocolEventType.TileDiscarded:
                    return ProjectedEventPayload.TileDiscarded(
                        RequireTurn(source, facts),
                        RequireSeat(source),
                        RequireSingleTile(source),
                        Require(facts?.RiichiDiscard, source.Type, "riichiDiscard"),
                        Require(facts?.Tsumogiri, source.Type, "tsumogiri"));
                case ProtocolEventType.ChiDeclared:
                    return ProjectedEventPayload.ChiDeclared(
                        RequireTurn(source, facts),
                        RequireSeat(source),
                        RequireMeld(source, facts),
                        Require(facts?.FromSeat, source.Type, "fromSeat"));
                case ProtocolEventType.PonDeclared:
                    return ProjectedEventPayload.PonDeclared(
                        RequireTurn(source, facts),
                        RequireSeat(source),
                        RequireMeld(source, facts),
                        Require(facts?.FromSeat, source.Type, "fromSeat"));
                case ProtocolEventType.KanDeclared:
                    return ProjectedEventPayload.KanDeclared(
                        RequireTurn(source, facts),
                        RequireSeat(source),
                        SelectKanMeld(source, facts),
                        KanTypeFor(source, facts));
                case ProtocolEventType.RinshanDraw:
                    return ProjectedEventPayload.RinshanDraw(
                        RequireTurn(source, facts),
                        RequireSeat(source),
                        RequireSingleTile(source));
                case ProtocolEventType.RiichiDeclared:
                    return ProjectedEventPayload.RiichiDeclared(
                        RequireTurn(source, facts),
                        RequireSeat(source),
                        Require(facts?.DiscardTileId, source.Type, "discardTileId"),
                        Require(facts?.DoubleRiichi, source.Type, "doubleRiichi"));
                case ProtocolEventType.TsumoWin:
                    return ProjectedEventPayload.TsumoWin(
                        RequireTurn(source, facts),
                        RequireSeat(source),
                        RequireSingleTile(source),
                        RequireYaku(source, facts),
                        Require(facts?.Han, source.Type, "han"),
                        Require(facts?.Fu, source.Type, "fu"),
                        Require(facts?.Score, source.Type, "score"),
                        facts?.Breakdown);
                case ProtocolEventType.RonWin:
                    return ProjectedEventPayload.RonWin(
                        RequireTurn(source, facts),
                        RequireSeat(source),
                        Require(facts?.LoserSeat, source.Type, "loserSeat"),
                        RequireSingleTile(source),
                        RequireYaku(source, facts),
                        Require(facts?.Han, source.Type, "han"),
                        Require(facts?.Fu, source.Type, "fu"),
                        Require(facts?.Score, source.Type, "score"),
                        facts?.Breakdown,
                        source.IsChankan);
                case ProtocolEventType.DoraRevealed:
                    return ProjectedEventPayload.DoraRevealed(
                        RequireTurn(source, facts),
                        RequireSingleTile(source),
                        source.IsUraDora,
                        source.IsUraDora && source.Visibility == ProtocolEventVisibility.SettlementPublic);
                case ProtocolEventType.CheatPointsChanged:
                    return ProjectedEventPayload.CheatPointsChanged(
                        RequireTurn(source, facts),
                        RequireSeat(source),
                        Require(source.CheatAmount, source.Type, "cheatAmount"),
                        Require(source.CheatBalance, source.Type, "cheatBalance"));
                case ProtocolEventType.DrawGame:
                    if (source.PublicReasonCode.Length == 0)
                    {
                        throw Missing(source.Type, "publicReasonCode");
                    }

                    return ProjectedEventPayload.DrawGame(
                        RequireTurn(source, facts),
                        source.PublicReasonCode,
                        RequireList(facts?.TenpaiPlayers, source.Type, "tenpaiPlayers"));
                case ProtocolEventType.ScoreSettled:
                    return ProjectedEventPayload.ScoreSettled(
                        RequireTurn(source, facts),
                        RequireList(facts?.Payments, source.Type, "payments"),
                        RequireList(facts?.NewScores, source.Type, "newScores"));
                case ProtocolEventType.RoundEnded:
                    return ProjectedEventPayload.RoundEnded(
                        RequireTurn(source, facts),
                        Require(facts?.RoundWind, source.Type, "roundWind"),
                        Require(facts?.RoundNumber, source.Type, "roundNumber"));
                case ProtocolEventType.MatchEnded:
                    return ProjectedEventPayload.MatchEnded(
                        RequireTurn(source, facts),
                        RequireList(facts?.FinalScores, source.Type, "finalScores"),
                        Require(facts?.WinnerSeat, source.Type, "winnerSeat"));
                case ProtocolEventType.SleeveBloomResolved:
                    return ProjectedEventPayload.SleeveBloomResolved(
                        RequireOwnerSeat(source),
                        RequireText(facts?.OfferId, source.Type, "offerId"),
                        Require(facts?.KeptFirst, source.Type, "keptFirst"),
                        facts?.ResultTileId);
                case ProtocolEventType.BeamSwapResolved:
                    return ProjectedEventPayload.BeamSwapResolved(
                        RequireOwnerSeat(source),
                        RequireText(facts?.OfferId, source.Type, "offerId"),
                        Require(facts?.BeamSwapResolution, source.Type, "beamSwapResolution"),
                        facts?.HandTileId,
                        facts?.TargetSlot);
                default:
                    throw new TableProjectionException(
                        TableProjectionErrorCode.UnsupportedEvent,
                        "Event type " + source.Type + " has no Contracts payload mapping.");
            }
        }

        private static TableOwnerPrivateView ValidateOwnerMatchesSnapshot(
            PlayerSnapshotView snapshot,
            TableOwnerPrivateView owner)
        {
            if (owner.Seat != snapshot.Seat)
            {
                throw Invalid("Owner view seat " + owner.Seat + " does not match snapshot seat " + snapshot.Seat + ".");
            }

            RequireSameTiles(owner.ClosedTiles, snapshot.Private.ClosedTiles, "closedTiles");
            if (owner.DrawnTileId != snapshot.Private.DrawnTileId)
            {
                throw Invalid("Owner drawn tile does not match the player snapshot.");
            }

            if (owner.Furiten != snapshot.Private.Furiten)
            {
                throw Invalid("Owner furiten does not match the player snapshot.");
            }

            RequireSameTiles(owner.DiscardHistory, snapshot.Private.DiscardHistory, "discardHistory");
            if (snapshot.Private.Cheat != null && snapshot.Private.Cheat.CheatPoints != owner.Cheat.Balance)
            {
                throw Invalid("Owner cheat balance does not match the player snapshot.");
            }

            return owner;
        }

        private static void RequireSameTiles(
            IReadOnlyList<uint> ownerTiles,
            IReadOnlyList<uint> snapshotTiles,
            string name)
        {
            if (ownerTiles.Count != snapshotTiles.Count)
            {
                throw Invalid("Owner " + name + " count does not match the player snapshot.");
            }

            for (int i = 0; i < ownerTiles.Count; i++)
            {
                if (ownerTiles[i] != snapshotTiles[i])
                {
                    throw Invalid("Owner " + name + " differs from the player snapshot at index " + i + ".");
                }
            }
        }

        private static PublicMatchView RebuildPublicMatchView(
            PublicMatchView source,
            IReadOnlyList<ProtocolEventRecord>? typedSettlementEvents,
            IReadOnlyList<TablePublicConcealedMeldFact>? concealedMeldFacts)
        {
            if (source == null)
            {
                throw new ArgumentNullException(nameof(source));
            }

            IReadOnlyList<ProtocolEventRecord> settlement = MergeSettlementEvents(
                source.SettlementEvents,
                typedSettlementEvents);
            PublicBoardView? board = source.Board == null
                ? null
                : WithConcealedMelds(source.Board, concealedMeldFacts);
            return new PublicMatchView(
                board,
                source.Session,
                source.Clocks,
                source.Paused,
                source.SettlementRoundId,
                settlement);
        }

        private static IReadOnlyList<ProtocolEventRecord> MergeSettlementEvents(
            IReadOnlyList<ProtocolEventRecord> source,
            IReadOnlyList<ProtocolEventRecord>? typed)
        {
            if (source.Count == 0)
            {
                if (typed != null && typed.Count > 0)
                {
                    throw Invalid("Typed settlement events were supplied for a snapshot that carries none.");
                }

                return Array.Empty<ProtocolEventRecord>();
            }

            var bySeq = new Dictionary<ulong, ProtocolEventRecord>();
            if (typed != null)
            {
                for (int i = 0; i < typed.Count; i++)
                {
                    ProtocolEventRecord record = typed[i];
                    if (record.ProjectionPayload == null)
                    {
                        throw Invalid("Typed settlement event " + record.Type + " has no Contracts payload.");
                    }

                    if (bySeq.ContainsKey(record.EventSeq.Value))
                    {
                        throw Invalid("Typed settlement events repeat event_seq " + record.EventSeq.Value + ".");
                    }

                    bySeq.Add(record.EventSeq.Value, record);
                }
            }
            else
            {
                // A previous mapper pass may already have typed the snapshot's events. Reusing
                // them is safe only when every one carries a body.
                for (int i = 0; i < source.Count; i++)
                {
                    if (source[i].ProjectionPayload == null)
                    {
                        throw Invalid("Settlement event " + source[i].EventSeq + " has no typed Contracts body.");
                    }
                }

                return source;
            }

            var result = new List<ProtocolEventRecord>(source.Count);
            for (int i = 0; i < source.Count; i++)
            {
                ProtocolEventRecord expected = source[i];
                if (!bySeq.TryGetValue(expected.EventSeq.Value, out ProtocolEventRecord? actual))
                {
                    throw Invalid("Settlement event " + expected.EventSeq + " has no typed Contracts body.");
                }

                if (actual.Type != expected.Type ||
                    actual.CommandVersion != expected.CommandVersion ||
                    actual.EventOrdinal != expected.EventOrdinal)
                {
                    throw Invalid("Settlement event " + expected.EventSeq + " does not match its source identity.");
                }

                bool settlementType = TableEventProjectionInput.IsSettlementType(actual.Type) ||
                                      (actual.Type == ProtocolEventType.DoraRevealed &&
                                       actual.ProjectionPayload!.IsUraDora);
                if (!settlementType)
                {
                    throw Invalid("Event " + actual.Type + " is not a settlement event and cannot replace a settlement body.");
                }

                result.Add(actual);
            }

            if (bySeq.Count != source.Count)
            {
                throw Invalid("Typed settlement events contain entries that are not in the snapshot.");
            }

            return new ReadOnlyCollection<ProtocolEventRecord>(result);
        }

        private static PublicBoardView WithConcealedMelds(
            PublicBoardView source,
            IReadOnlyList<TablePublicConcealedMeldFact>? facts)
        {
            var bySeat = new Dictionary<int, List<ConcealedMeldView>>();
            var seats = new HashSet<int>();
            for (int i = 0; i < source.Players.Count; i++)
            {
                seats.Add(source.Players[i].Seat);
            }

            if (facts != null)
            {
                for (int i = 0; i < facts.Count; i++)
                {
                    TablePublicConcealedMeldFact fact = facts[i];
                    if (!seats.Contains(fact.Seat))
                    {
                        throw Invalid("A concealed-meld fact targets seat " + fact.Seat + ", which is not in the public board.");
                    }

                    if (!bySeat.TryGetValue(fact.Seat, out List<ConcealedMeldView>? list))
                    {
                        list = new List<ConcealedMeldView>();
                        bySeat.Add(fact.Seat, list);
                    }

                    list.Add(new ConcealedMeldView(ProtocolMeldType.ClosedKan, fact.TileCount, ProtocolConstants.NoSeat));
                }
            }

            var players = new List<PlayerPublicView>(source.Players.Count);
            for (int i = 0; i < source.Players.Count; i++)
            {
                PlayerPublicView player = source.Players[i];
                IReadOnlyList<ConcealedMeldView>? replacement = bySeat.TryGetValue(player.Seat, out List<ConcealedMeldView>? supplied)
                    ? supplied
                    : null;
                players.Add(new PlayerPublicView(
                    player.Seat,
                    player.HandCount,
                    player.Melds,
                    player.Discards,
                    player.Riichi,
                    replacement ?? player.ConcealedMelds));
            }

            return new PublicBoardView(
                source.Phase,
                source.RoundWind,
                source.RoundNumber,
                source.Honba,
                source.RiichiSticks,
                source.DealerSeat,
                source.CurrentSeat,
                source.WallRemaining,
                source.DoraIndicators,
                source.Scores,
                players,
                source.LastDiscard,
                source.Paused);
        }

        /// <summary>
        /// The owner's real hand identities for the first-tile-mark selection contract.
        /// Closed tiles plus the drawn tile are always exactly the owner's 13/14 physical
        /// hand entities; no other seat, wall order or seed enters this list.
        /// </summary>
        private static IReadOnlyList<uint> OwnerSelectableTileIds(TableOwnerPrivateView owner)
        {
            var ids = new List<uint>(owner.ClosedTiles.Count + (owner.DrawnTileId.HasValue ? 1 : 0));
            for (int i = 0; i < owner.ClosedTiles.Count; i++)
            {
                ids.Add(owner.ClosedTiles[i]);
            }

            if (owner.DrawnTileId.HasValue && !ids.Contains(owner.DrawnTileId.Value))
            {
                ids.Add(owner.DrawnTileId.Value);
            }

            return ids;
        }
        private static TileMarkView MapTileMark(
            IReadOnlyList<TableOwnerMarkGroupView> groups,
            IReadOnlyList<uint> selectableTileIds, int required, bool isSkunk,
            bool revealMarkedTileLocations = false)
        {
            var mapped = new List<TileMarkGroupView>(groups.Count);
            for (int i = 0; i < groups.Count; i++)
            {
                TableOwnerMarkGroupView group = groups[i];
                var tiles = new List<MarkedTileView>(group.TileIds.Count);
                bool hasAuthorizedLocations = revealMarkedTileLocations && group.Locations.Count == group.TileIds.Count;
                for (int t = 0; t < group.TileIds.Count; t++)
                {
                    int? remaining = group.Remaining.Count > t ? group.Remaining[t] : (int?)null;
                    if (hasAuthorizedLocations)
                    {
                        TableOwnerMarkedTileView loc = group.Locations[t];
                        tiles.Add(new MarkedTileView(loc.TileId, loc.Area, loc.Seat, loc.RiverPosition, remaining));
                    }
                    else
                    {
                        // P3.2a/remote default carries identity and group generation only.
                        tiles.Add(new MarkedTileView(group.TileIds[t], string.Empty, ProtocolConstants.NoSeat, 0, remaining));
                    }
                }

                mapped.Add(new TileMarkGroupView(
                    group.GroupId,
                    tiles,
                    group.CreatedRoundId,
                    group.CreatedRoundOrdinal,
                    group.ExpiresAfterRoundOrdinal, group.FutureRoundsRemaining));
            }

            var marked = new HashSet<uint>();
            foreach (var group in groups)
                foreach (uint id in group.TileIds) marked.Add(id);
            var choices = new List<uint>();
            foreach (uint id in selectableTileIds)
                if (!marked.Contains(id)) choices.Add(id);
            return new TileMarkView(choices, mapped, required, isSkunk);
        }

        private static SleeveBloomView MapSleeveBloom(
            TableOwnerSleeveBloomOfferView offer,
            TableProjectionTimeContext time,
            long? runtimeRemainingMillis = null)
        {
            bool hasDeadline = offer.DeadlineMillis > 0;
            bool bootMatches = string.IsNullOrEmpty(offer.BootId) ||
                               string.Equals(offer.BootId, time.CurrentBootId, StringComparison.Ordinal);
            long remaining = hasDeadline && bootMatches
                ? Remaining(offer.DeadlineMillis, time.MonotonicNowMs)
                : 0;
            if (!hasDeadline && runtimeRemainingMillis.HasValue)
            {
                hasDeadline = true;
                remaining = runtimeRemainingMillis.Value;
            }
            return new SleeveBloomView(
                offer.OfferId,
                offer.Mode == Mahjong.Domain.Cheat.SleeveBloomOfferMode.Immediate
                    ? ProjectionSleeveBloomMode.Immediate
                    : ProjectionSleeveBloomMode.OffTurn,
                offer.FirstTileId,
                offer.SecondTileId,
                hasDeadline,
                remaining,
                offer.WindowId,
                null,
                unchecked((uint)offer.CreatedTurnNumber),
                MapDrawKind(offer.DrawKind),
                offer.ThirdTileId,
                offer.FirstCanTsumo,
                offer.FirstCanClosedKan,
                offer.SecondCanTsumo,
                offer.SecondCanClosedKan,
                offer.ThirdCanTsumo,
                offer.ThirdCanClosedKan);
        }

        private static BeamSwapView MapBeamSwap(
            TableOwnerBeamSwapOfferView offer,
            IReadOnlyList<TableOwnerMarkGroupView> markGroups,
            Mahjong.Domain.Cheat.CheatLifecycleMode lifecycleMode,
            long? runtimeRemainingMillis = null)
        {
            var marked = new HashSet<uint>();
            for (int g = 0; g < markGroups.Count; g++)
            {
                IReadOnlyList<uint> tiles = markGroups[g].TileIds;
                for (int t = 0; t < tiles.Count; t++)
                {
                    marked.Add(tiles[t]);
                }
            }

            bool redactUnmarked = lifecycleMode == Mahjong.Domain.Cheat.CheatLifecycleMode.RuntimeArming;
            var candidates = new List<BeamSwapCandidateView>(offer.Candidates.Count);
            for (int i = 0; i < offer.Candidates.Count; i++)
            {
                TableOwnerBeamSwapCandidateView candidate = offer.Candidates[i];
                uint? visibleTileId = !redactUnmarked || marked.Contains(candidate.TileId)
                    ? candidate.TileId
                    : (uint?)null;
                candidates.Add(new BeamSwapCandidateView(
                    unchecked((uint)candidate.SlotIndex),
                    MapSlotKind(candidate.SlotKind),
                    unchecked((uint)candidate.SlotIndex),
                    visibleTileId,
                    "cand-" + i));
            }

            bool hasDeadline = lifecycleMode == Mahjong.Domain.Cheat.CheatLifecycleMode.RuntimeArming &&
                               runtimeRemainingMillis.HasValue;
            long remaining = hasDeadline ? runtimeRemainingMillis!.Value : 0L;
            return new BeamSwapView(
                offer.OfferId,
                candidates,
                offer.EligibleHandTileIds,
                hasDeadline,
                remaining,
                offer.DrawnTileId);
        }

        private static long Remaining(long deadlineMillis, long nowMillis)
        {
            if (deadlineMillis <= nowMillis)
            {
                return 0;
            }

            return deadlineMillis - nowMillis;
        }

        private static ProjectionSleeveBloomDrawKind MapDrawKind(Mahjong.Domain.Cheat.SleeveBloomDrawKind kind)
        {
            switch (kind)
            {
                case Mahjong.Domain.Cheat.SleeveBloomDrawKind.DealExtra: return ProjectionSleeveBloomDrawKind.DealExtra;
                case Mahjong.Domain.Cheat.SleeveBloomDrawKind.Normal: return ProjectionSleeveBloomDrawKind.Normal;
                case Mahjong.Domain.Cheat.SleeveBloomDrawKind.Rinshan: return ProjectionSleeveBloomDrawKind.Rinshan;
                default: throw new TableProjectionException(TableProjectionErrorCode.InvalidPayload, "Unknown sleeve draw kind.");
            }
        }

        private static ProjectionBeamSwapSlotKind MapSlotKind(Mahjong.Domain.Cheat.BeamSwapSlotKind kind)
        {
            switch (kind)
            {
                case Mahjong.Domain.Cheat.BeamSwapSlotKind.WallSlot: return ProjectionBeamSwapSlotKind.Wall;
                case Mahjong.Domain.Cheat.BeamSwapSlotKind.DeadWallSlot: return ProjectionBeamSwapSlotKind.DeadWall;
                case Mahjong.Domain.Cheat.BeamSwapSlotKind.ReplacementSlot: return ProjectionBeamSwapSlotKind.Replacement;
                default: throw new TableProjectionException(TableProjectionErrorCode.InvalidPayload, "Unknown beam slot kind.");
            }
        }

        private static MeldView RequireMeld(TableProjectedEvent source, TableProjectionEventFacts? facts)
        {
            MeldView? meld = facts?.Meld;
            if (meld == null)
            {
                throw Missing(source.Type, "meld");
            }

            ProtocolMeldType requiredType = source.Type == ProtocolEventType.PonDeclared
                ? ProtocolMeldType.Pon
                : ProtocolMeldType.Chi;
            if (meld.Type != requiredType || meld.TileIds.Count != 3)
            {
                throw Invalid("Supplemental " + source.Type + " facts require the matching three-tile meld type.");
            }

            var seen = new HashSet<uint>();
            bool containsCalled = false;
            for (int i = 0; i < meld.TileIds.Count; i++)
            {
                if (!seen.Add(meld.TileIds[i]))
                {
                    throw Invalid("Supplemental " + source.Type + " meld repeats a physical tile.");
                }

                if (meld.CalledTileId.HasValue && meld.TileIds[i] == meld.CalledTileId.Value)
                    containsCalled = true;
            }

            if (!meld.CalledTileId.HasValue || !containsCalled || meld.FromSeat != facts!.FromSeat)
            {
                throw Invalid("Supplemental " + source.Type + " meld has inconsistent called tile/fromSeat facts.");
            }

            if (source.TileIds.Count == 1)
            {
                if (source.TileIds[0] != meld.CalledTileId.Value)
                {
                    throw Invalid("Supplemental called tile differs from the committed " + source.Type + " event.");
                }
            }
            else
            {
                if (source.TileIds.Count != 3)
                {
                    throw Invalid("A public " + source.Type + " event requires its complete three-tile source or meld.");
                }

                for (int i = 0; i < meld.TileIds.Count; i++)
                {
                    if (meld.TileIds[i] != source.TileIds[i])
                    {
                        throw Invalid("Supplemental meld tile differs from the projected event tile at index " + i + ".");
                    }
                }
            }

            return meld;
        }

        private static MeldView? SelectKanMeld(TableProjectedEvent source, TableProjectionEventFacts? facts)
        {
            MeldView? meld = facts?.Meld;

            // The projected tile list, not the visibility enum, is the redaction boundary: a
            // spectator/other-seat closed kan has zero identities, while the owner stream keeps
            // all four. Never let supplemental facts reintroduce identities that were redacted.
            if (source.IsClosedKan && source.TileIds.Count == 0)
            {
                if (meld != null && meld.TileIds.Count > 0)
                {
                    throw Invalid("A public closed-kan event must not carry tile identities.");
                }

                return null;
            }

            if (meld == null)
            {
                if (source.IsClosedKan || source.TileIds.Count > 0)
                {
                    throw Missing(source.Type, "meld");
                }

                return null;
            }

            if (source.IsClosedKan != (meld.Type == ProtocolMeldType.ClosedKan))
            {
                throw Invalid("The supplemental kan meld disagrees with the committed closed-kan flag.");
            }

            if (source.IsClosedKan && meld.TileIds.Count != 4)
            {
                throw Invalid("A closed kan requires all four owner tile identities.");
            }

            if (source.TileIds.Count == 4)
            {
                if (meld.TileIds.Count != 4)
                {
                    throw Invalid("A closed kan requires all four owner tile identities.");
                }

                for (int i = 0; i < 4; i++)
                {
                    if (meld.TileIds[i] != source.TileIds[i])
                    {
                        throw Invalid("Supplemental kan tile differs from the projected owner tile at index " + i + ".");
                    }
                }
            }
            else if (source.TileIds.Count == 1)
            {
                bool found = false;
                for (int i = 0; i < meld.TileIds.Count; i++)
                {
                    if (meld.TileIds[i] == source.TileIds[0])
                    {
                        found = true;
                        break;
                    }
                }

                if (!found)
                {
                    throw Invalid("Supplemental kan meld does not contain the projected called tile.");
                }
            }

            return meld;
        }

        private static ProtocolMeldType KanTypeFor(TableProjectedEvent source, TableProjectionEventFacts? facts)
        {
            if (source.IsClosedKan)
            {
                return ProtocolMeldType.ClosedKan;
            }

            if (facts?.Meld != null)
            {
                ProtocolMeldType type = facts.Meld.Type;
                if (type == ProtocolMeldType.OpenKan || type == ProtocolMeldType.ClosedKan || type == ProtocolMeldType.AddedKan)
                {
                    return type;
                }
            }

            throw Missing(source.Type, "meld/kanType");
        }

        private static IReadOnlyList<YakuView> RequireYaku(TableProjectedEvent source, TableProjectionEventFacts? facts)
        {
            if (facts?.Yaku == null)
            {
                throw Missing(source.Type, "yaku");
            }

            return facts.Yaku;
        }

        private static uint RequireTurn(TableProjectedEvent source, TableProjectionEventFacts? facts)
        {
            if (source.Type == ProtocolEventType.SleeveBloomResolved ||
                source.Type == ProtocolEventType.BeamSwapResolved)
            {
                return 0;
            }

            return Require(facts?.TurnNumber, source.Type, "turnNumber");
        }

        private static int RequireSeat(TableProjectedEvent source)
        {
            if (source.Seat < ProtocolConstants.MinSeat || source.Seat > ProtocolConstants.MaxSeat)
            {
                throw Invalid(source.Type + " has no owner/player seat.");
            }

            return source.Seat;
        }

        private static int RequireOwnerSeat(TableProjectedEvent source)
        {
            if (source.Seat < ProtocolConstants.MinSeat || source.Seat > ProtocolConstants.MaxSeat)
            {
                throw Missing(source.Type, "ownerSeat");
            }

            return source.Seat;
        }

        private static uint RequireSingleTile(TableProjectedEvent source)
        {
            if (source.TileIds.Count != 1)
            {
                throw Invalid(source.Type + " requires exactly one projected tile identity.");
            }

            return source.TileIds[0];
        }

        private static T Require<T>(T? value, ProtocolEventType type, string name)
            where T : struct
        {
            if (!value.HasValue)
            {
                throw Missing(type, name);
            }

            return value.Value;
        }

        private static string RequireText(string? value, ProtocolEventType type, string name)
        {
            if (string.IsNullOrEmpty(value))
            {
                throw Missing(type, name);
            }

            return value;
        }

        private static IReadOnlyList<T> RequireList<T>(IReadOnlyList<T>? value, ProtocolEventType type, string name)
        {
            if (value == null)
            {
                throw Missing(type, name);
            }

            return value;
        }

        private static TableProjectionException Missing(ProtocolEventType type, string fact)
        {
            return new TableProjectionException(
                TableProjectionErrorCode.InvalidPayload,
                "Event " + type + " requires an explicit " + fact + " fact; the P3.2a projection does not carry it.");
        }

        private static TableProjectionException Invalid(string message)
        {
            return new TableProjectionException(TableProjectionErrorCode.InvalidPayload, message);
        }
    }
}
