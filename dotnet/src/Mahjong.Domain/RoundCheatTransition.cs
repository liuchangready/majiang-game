using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using Mahjong.Domain.Cheat;

namespace Mahjong.Domain
{
    /// <summary>
    /// The seven authoritative cheat command kinds. Values mirror the frozen protocol
    /// <c>CommandKind</c> order (SubmitTileMark..SubmitBeamSwapChoice) but are defined here so
    /// Domain never references Contracts. Values must not be reordered.
    /// </summary>
    public enum RoundCheatAction : byte
    {
        SubmitTileMark = 0,
        SubmitSleeveBloom = 1,
        SubmitSleeveBloomChoice = 2,
        SubmitSleeveBloomOffTurn = 3,
        SubmitSleeveBloomOffTurnChoice = 4,
        SubmitBeamSwap = 5,
        SubmitBeamSwapChoice = 6,
        ArmDrawCheat = 7
    }

    /// <summary>Stable rejections added by the cheat execution bridge.</summary>
    public enum RoundCheatErrorCode : byte
    {
        None = 0,
        InvalidCommand = 1,
        RoundMismatch = 2,
        RoundFinished = 3,
        ContextMismatch = 4,
        NotConfigured = 5,
        CheatRejected = 6
    }

    /// <summary>
    /// Immutable, typed cheat payload. Exactly the fields admitted by the command action are
    /// present; every other field must be absent. There is no arbitrary dictionary/reducer
    /// surface and no caller-supplied CheatState, map, balance or candidate list.
    /// </summary>
    public sealed class RoundCheatPayload
    {
        private static readonly ReadOnlyCollection<TileId> NoTiles =
            new ReadOnlyCollection<TileId>(new List<TileId>());

        private RoundCheatPayload(
            string? groupId,
            IReadOnlyList<TileId>? tiles,
            string? offerId,
            SleeveBloomKeep? keep,
            string? windowId,
            BeamSwapAction? action,
            TileId? handTile,
            BeamSwapSlot? targetSlot,
            int? candidateIndex = null,
            ArmedDrawCheatKind? armKind = null,
            long? expectedArmRevision = null,
            int? expectedTargetDrawOrdinal = null,
            string? candidateId = null)
        {
            GroupId = groupId;
            Tiles = tiles == null
                ? NoTiles
                : new ReadOnlyCollection<TileId>(new List<TileId>(tiles));
            OfferId = offerId;
            Keep = keep;
            WindowId = windowId;
            Action = action;
            HandTile = handTile;
            TargetSlot = targetSlot;
            CandidateIndex = candidateIndex;
            CandidateId = candidateId;
            ArmKind = armKind;
            ExpectedArmRevision = expectedArmRevision;
            ExpectedTargetDrawOrdinal = expectedTargetDrawOrdinal;
        }

        public string? GroupId { get; }

        public IReadOnlyList<TileId> Tiles { get; }

        public string? OfferId { get; }

        public SleeveBloomKeep? Keep { get; }

        public string? WindowId { get; }

        public BeamSwapAction? Action { get; }

        public TileId? HandTile { get; }

        public BeamSwapSlot? TargetSlot { get; }

        public int? CandidateIndex { get; }

        public string? CandidateId { get; }

        public ArmedDrawCheatKind? ArmKind { get; }

        public long? ExpectedArmRevision { get; }

        public int? ExpectedTargetDrawOrdinal { get; }

        public static RoundCheatPayload TileMark(string groupId, IReadOnlyList<TileId> tiles)
        {
            if (string.IsNullOrWhiteSpace(groupId))
            {
                throw new ArgumentException("Tile mark group id cannot be blank.", nameof(groupId));
            }

            if (tiles == null || (tiles.Count != TileMarkGroup.Size && tiles.Count != TileMarkGroup.SnailSize))
            {
                throw new ArgumentException("Tile mark requires three or four physical tiles.", nameof(tiles));
            }

            var seen = new bool[TileId.Count];
            var copy = new TileId[tiles.Count];
            for (int i = 0; i < copy.Length; i++)
            {
                TileId tile = tiles[i];
                if (seen[tile.Value])
                {
                    throw new ArgumentException("Tile mark contains a duplicate tile.", nameof(tiles));
                }

                seen[tile.Value] = true;
                copy[i] = tile;
            }

            return new RoundCheatPayload(groupId, copy, null, null, null, null, null, null);
        }

        public static RoundCheatPayload SleeveBloom() =>
            new RoundCheatPayload(null, null, null, null, null, null, null, null);

        public static RoundCheatPayload SleeveBloomChoice(string offerId, SleeveBloomKeep keep)
        {
            if (string.IsNullOrWhiteSpace(offerId))
            {
                throw new ArgumentException("Sleeve bloom choice requires an offer id.", nameof(offerId));
            }

            if (!Enum.IsDefined(typeof(SleeveBloomKeep), keep))
            {
                throw new ArgumentOutOfRangeException(nameof(keep), keep, "Unknown sleeve bloom keep value.");
            }

            return new RoundCheatPayload(null, null, offerId, keep, null, null, null, null);
        }

        public static RoundCheatPayload OffTurn(string windowId)
        {
            if (string.IsNullOrWhiteSpace(windowId))
            {
                throw new ArgumentException("Off-turn sleeve bloom requires a window id.", nameof(windowId));
            }

            return new RoundCheatPayload(null, null, null, null, windowId, null, null, null);
        }

        public static RoundCheatPayload OffTurnChoice(string offerId, SleeveBloomKeep keep)
        {
            RoundCheatPayload payload = SleeveBloomChoice(offerId, keep);
            return new RoundCheatPayload(
                null,
                null,
                payload.OfferId,
                payload.Keep,
                null,
                null,
                null,
                null);
        }

        public static RoundCheatPayload BeamSwap() =>
            new RoundCheatPayload(null, null, null, null, null, null, null, null);

        public static RoundCheatPayload BeamSwapChoice(
            string offerId,
            BeamSwapAction action,
            TileId? handTile,
            BeamSwapSlot? targetSlot,
            int? candidateIndex = null,
            string? candidateId = null)
        {
            if (string.IsNullOrWhiteSpace(offerId))
            {
                throw new ArgumentException("Beam swap choice requires an offer id.", nameof(offerId));
            }

            if (!Enum.IsDefined(typeof(BeamSwapAction), action))
            {
                throw new ArgumentOutOfRangeException(nameof(action), action, "Unknown beam swap action.");
            }

            if (action == BeamSwapAction.Swap)
            {
                if (!handTile.HasValue || (!targetSlot.HasValue && !candidateIndex.HasValue && string.IsNullOrEmpty(candidateId)))
                {
                    throw new ArgumentException("A SWAP choice requires a hand tile and target slot or candidate id.");
                }
            }
            else if (handTile.HasValue || targetSlot.HasValue || candidateIndex.HasValue || !string.IsNullOrEmpty(candidateId))
            {
                throw new ArgumentException("KEEP_ORIGINAL takes no hand tile, target slot, or candidate id.");
            }

            return new RoundCheatPayload(
                null,
                null,
                offerId,
                null,
                null,
                action,
                handTile,
                targetSlot,
                candidateIndex,
                null,
                null,
                null,
                candidateId);
        }

        public static RoundCheatPayload ArmDrawCheat(
            ArmedDrawCheatKind armKind,
            long? expectedArmRevision = null,
            int? expectedTargetDrawOrdinal = null)
        {
            if (!Enum.IsDefined(typeof(ArmedDrawCheatKind), armKind))
            {
                throw new ArgumentOutOfRangeException(nameof(armKind), armKind, "Unknown armed draw cheat kind.");
            }

            return new RoundCheatPayload(
                null,
                null,
                null,
                null,
                null,
                null,
                null,
                null,
                null,
                armKind,
                expectedArmRevision,
                expectedTargetDrawOrdinal);
        }

        internal void ValidateFor(RoundCheatAction action)
        {
            switch (action)
            {
                case RoundCheatAction.SubmitTileMark:
                    if (GroupId == null || (Tiles.Count != TileMarkGroup.Size && Tiles.Count != TileMarkGroup.SnailSize) || OfferId != null || Keep.HasValue ||
                        WindowId != null || Action.HasValue || HandTile.HasValue || TargetSlot.HasValue ||
                        CandidateIndex.HasValue || ArmKind.HasValue)
                    {
                        throw new ArgumentException("The payload does not match SubmitTileMark.");
                    }

                    break;
                case RoundCheatAction.SubmitSleeveBloom:
                case RoundCheatAction.SubmitBeamSwap:
                    if (GroupId != null || Tiles.Count != 0 || OfferId != null || Keep.HasValue ||
                        WindowId != null || Action.HasValue || HandTile.HasValue || TargetSlot.HasValue ||
                        CandidateIndex.HasValue || ArmKind.HasValue)
                    {
                        throw new ArgumentException("The payload does not match an activation command.");
                    }

                    break;
                case RoundCheatAction.SubmitSleeveBloomChoice:
                case RoundCheatAction.SubmitSleeveBloomOffTurnChoice:
                    if (GroupId != null || Tiles.Count != 0 || string.IsNullOrWhiteSpace(OfferId) ||
                        !Keep.HasValue || WindowId != null || Action.HasValue ||
                        HandTile.HasValue || TargetSlot.HasValue || CandidateIndex.HasValue || ArmKind.HasValue)
                    {
                        throw new ArgumentException("The payload does not match a sleeve bloom choice.");
                    }

                    break;
                case RoundCheatAction.SubmitSleeveBloomOffTurn:
                    if (GroupId != null || Tiles.Count != 0 || OfferId != null || Keep.HasValue ||
                        string.IsNullOrWhiteSpace(WindowId) || Action.HasValue ||
                        HandTile.HasValue || TargetSlot.HasValue || CandidateIndex.HasValue || ArmKind.HasValue)
                    {
                        throw new ArgumentException("The payload does not match SubmitSleeveBloomOffTurn.");
                    }

                    break;
                case RoundCheatAction.SubmitBeamSwapChoice:
                    if (GroupId != null || Tiles.Count != 0 || string.IsNullOrWhiteSpace(OfferId) ||
                        Keep.HasValue || WindowId != null || !Action.HasValue || ArmKind.HasValue)
                    {
                        throw new ArgumentException("The payload does not match SubmitBeamSwapChoice.");
                    }

                    if (Action.Value == BeamSwapAction.Swap &&
                        (!HandTile.HasValue || (!TargetSlot.HasValue && !CandidateIndex.HasValue && string.IsNullOrEmpty(CandidateId))))
                    {
                        throw new ArgumentException("A SWAP choice requires a hand tile and target slot or candidate id.");
                    }

                    if (Action.Value == BeamSwapAction.KeepOriginal &&
                        (HandTile.HasValue || TargetSlot.HasValue || CandidateIndex.HasValue || !string.IsNullOrEmpty(CandidateId)))
                    {
                        throw new ArgumentException("KEEP_ORIGINAL takes no hand tile, target slot, or candidate id.");
                    }

                    break;
                case RoundCheatAction.ArmDrawCheat:
                    if (GroupId != null || Tiles.Count != 0 || OfferId != null || Keep.HasValue ||
                        WindowId != null || Action.HasValue || HandTile.HasValue || TargetSlot.HasValue ||
                        CandidateIndex.HasValue || CandidateId != null || !ArmKind.HasValue)
                    {
                        throw new ArgumentException("The payload does not match ArmDrawCheat.");
                    }

                    break;
                default:
                    throw new ArgumentOutOfRangeException(nameof(action), action, "Unknown cheat action.");
            }
        }
    }

    /// <summary>
    /// One typed cheat command. It carries only the business request and its stable request id;
    /// the caller cannot supply a round context, map, cheat state, balance or candidate result.
    /// </summary>
    public sealed class RoundCheatCommand
    {
        public RoundCheatCommand(
            string roundId,
            int seat,
            RoundCheatAction action,
            string requestId,
            RoundCheatPayload payload)
        {
            if (string.IsNullOrWhiteSpace(roundId))
            {
                throw new ArgumentException("RoundId cannot be blank.", nameof(roundId));
            }

            if (seat < 0 || seat > 3)
            {
                throw new ArgumentOutOfRangeException(nameof(seat), seat, "Seat must be 0..3.");
            }

            if (!Enum.IsDefined(typeof(RoundCheatAction), action))
            {
                throw new ArgumentOutOfRangeException(nameof(action), action, "Unknown cheat action.");
            }

            if (string.IsNullOrWhiteSpace(requestId))
            {
                throw new ArgumentException("Request id cannot be blank.", nameof(requestId));
            }

            if (payload == null)
            {
                throw new ArgumentNullException(nameof(payload));
            }

            payload.ValidateFor(action);
            RoundId = roundId;
            Seat = seat;
            Action = action;
            RequestId = requestId;
            Payload = payload;
        }

        public string RoundId { get; }

        public int Seat { get; }

        public RoundCheatAction Action { get; }

        public string RequestId { get; }

        public RoundCheatPayload Payload { get; }
    }

    /// <summary>One authoritative cheat event plus the concrete facts needed for its projection.</summary>
    public sealed class RoundCheatEvent
    {
        public RoundCheatEvent(
            CheatEvent value,
            string? offerId,
            SleeveBloomKeep? keep,
            BeamSwapAction? action,
            TileId? resultTile,
            TileId? handTile,
            BeamSwapSlot? targetSlot,
            int turnNumber)
        {
            Value = value ?? throw new ArgumentNullException(nameof(value));
            OfferId = offerId;
            Keep = keep;
            Action = action;
            ResultTile = resultTile;
            HandTile = handTile;
            TargetSlot = targetSlot;
            if (turnNumber < 0)
            {
                throw new ArgumentOutOfRangeException(nameof(turnNumber), turnNumber, "Turn number must be non-negative.");
            }

            TurnNumber = turnNumber;
        }

        public CheatEvent Value { get; }

        public string? OfferId { get; }

        public SleeveBloomKeep? Keep { get; }

        public BeamSwapAction? Action { get; }

        public TileId? ResultTile { get; }

        public TileId? HandTile { get; }

        public BeamSwapSlot? TargetSlot { get; }

        public int TurnNumber { get; }
    }

    /// <summary>
    /// One pure cheat candidate: the exact next cheat aggregate, the next round (one version
    /// step through the Domain bridge) and the private events. A rejection with
    /// <see cref="CheatTransition.Success"/> false but <see cref="Changed"/> true still carries
    /// a candidate: the forced FIRST settlement must be persisted even though the caller is
    /// told the command was rejected.
    /// </summary>
    public sealed class RoundCheatChange
    {
        private readonly ReadOnlyCollection<RoundCheatEvent> _events;

        internal RoundCheatChange(
            RoundChange roundChange,
            CheatState cheatState,
            IReadOnlyList<RoundCheatEvent> events,
            bool accepted,
            CheatErrorCode error,
            string message)
        {
            RoundChange = roundChange;
            CheatState = cheatState;
            _events = new ReadOnlyCollection<RoundCheatEvent>(new List<RoundCheatEvent>(events));
            Accepted = accepted;
            Error = error;
            Message = message ?? string.Empty;
        }

        public RoundChange RoundChange { get; }

        public CheatState CheatState { get; }

        public IReadOnlyList<RoundCheatEvent> Events => _events;

        /// <summary>True only when the P1.4 transition reported Success.</summary>
        public bool Accepted { get; }

        /// <summary>Always true for a candidate; a plain no-op/rejection has no candidate.</summary>
        public bool Changed => true;

        public CheatErrorCode Error { get; }

        public string Message { get; }
    }

    /// <summary>Pure prepare result. A rejection without a change has no state and no version step.</summary>
    public sealed class RoundCheatPreparation
    {
        private RoundCheatPreparation(
            RoundCheatChange? change,
            RoundCheatErrorCode error,
            CheatErrorCode cheatError,
            string message)
        {
            Change = change;
            Error = error;
            CheatError = cheatError;
            Message = message ?? string.Empty;
        }

        public bool IsReady => Change != null;

        public RoundCheatChange? Change { get; }

        public RoundCheatErrorCode Error { get; }

        public CheatErrorCode CheatError { get; }

        public string Message { get; }

        internal static RoundCheatPreparation Ready(RoundCheatChange change) =>
            new RoundCheatPreparation(change, RoundCheatErrorCode.None, CheatErrorCode.None, string.Empty);

        internal static RoundCheatPreparation Rejected(
            RoundCheatErrorCode error,
            CheatErrorCode cheatError,
            string message) =>
            new RoundCheatPreparation(null, error, cheatError, message);
    }

    /// <summary>
    /// Durable replay input: the exact command plus the authoritative context values that the
    /// actor injected at execution time. The clock is never re-read during cold recovery.
    /// </summary>
    public sealed class RoundCheatJournal
    {
        public RoundCheatJournal(
            RoundCheatCommand command,
            int turnNumber,
            long nowMillis,
            int roundOrdinal,
            SleeveBloomDrawKind lastDrawKind,
            string? bootId = null)
        {
            Command = command ?? throw new ArgumentNullException(nameof(command));
            if (turnNumber < 0)
            {
                throw new ArgumentOutOfRangeException(nameof(turnNumber), turnNumber, "Turn number must be non-negative.");
            }

            if (nowMillis < 0)
            {
                throw new ArgumentOutOfRangeException(nameof(nowMillis), nowMillis, "Now must be non-negative.");
            }

            if (roundOrdinal < 0)
            {
                throw new ArgumentOutOfRangeException(nameof(roundOrdinal), roundOrdinal, "Round ordinal must be non-negative.");
            }

            if (!Enum.IsDefined(typeof(SleeveBloomDrawKind), lastDrawKind))
            {
                throw new ArgumentOutOfRangeException(nameof(lastDrawKind), lastDrawKind, "Unknown draw kind.");
            }

            TurnNumber = turnNumber;
            NowMillis = nowMillis;
            RoundOrdinal = roundOrdinal;
            LastDrawKind = lastDrawKind;
            BootId = bootId ?? string.Empty;
        }

        public RoundCheatCommand Command { get; }

        public int TurnNumber { get; }

        public long NowMillis { get; }

        public int RoundOrdinal { get; }

        public SleeveBloomDrawKind LastDrawKind { get; }

        public string BootId { get; }
    }

    /// <summary>
    /// Pure G1/N-1b bridge from the seven public cheat commands to the unique P1.4
    /// <see cref="CheatSubmission"/> transition surface. Every method is a total function of
    /// immutable inputs; no clock, random source, protocol type or mutable actor state is read.
    /// </summary>
    public static class RoundCheatTransition
    {
        public static RoundCheatPreparation Prepare(
            RoundStateMachine round,
            CheatState? cheat,
            RoundCheatCommand command,
            CheatTurnContext context,
            CheatEconomyConfig economy,
            SleeveBloomConfig sleeveConfig) =>
            Prepare(round, cheat, command, context, economy, sleeveConfig, protectOffTurnThird: true);

        /// <summary>
        /// Prepares a cheat command using configurable off-turn third protection.
        /// Passing <c>protectOffTurnThird: false</c> is reserved exclusively for legacy v5 journal recovery.
        /// </summary>
        public static RoundCheatPreparation Prepare(
            RoundStateMachine round,
            CheatState? cheat,
            RoundCheatCommand command,
            CheatTurnContext context,
            CheatEconomyConfig economy,
            SleeveBloomConfig sleeveConfig,
            bool protectOffTurnThird) =>
            Prepare(round, cheat, command, context, economy, sleeveConfig, protectOffTurnThird, requireArmConcurrencyFences: true);

        public static RoundCheatPreparation Prepare(
            RoundStateMachine round,
            CheatState? cheat,
            RoundCheatCommand command,
            CheatTurnContext context,
            CheatEconomyConfig economy,
            SleeveBloomConfig sleeveConfig,
            bool protectOffTurnThird,
            bool requireArmConcurrencyFences)
        {
            if (round == null) throw new ArgumentNullException(nameof(round));
            if (command == null) throw new ArgumentNullException(nameof(command));
            if (context == null) throw new ArgumentNullException(nameof(context));
            if (economy == null) throw new ArgumentNullException(nameof(economy));
            if (sleeveConfig == null) throw new ArgumentNullException(nameof(sleeveConfig));

            RoundCheatPreparation? guard = Guard(round, cheat, command, context);
            if (guard != null)
            {
                return guard;
            }

            CheatState before = cheat!;
            if (before.LifecycleMode != CheatLifecycleMode.RuntimeArming &&
                round.Spec.ConfirmSeatZeroDraw &&
                command.Action == RoundCheatAction.SubmitSleeveBloomOffTurn)
                return RoundCheatPreparation.Rejected(RoundCheatErrorCode.CheatRejected, CheatErrorCode.Disabled,
                    "This table activates sleeve bloom on the player's confirmed draw.");

            if (before.LifecycleMode != CheatLifecycleMode.RuntimeArming &&
                round.Spec.ConfirmsDraw(command.Seat) &&
                command.Action == RoundCheatAction.SubmitSleeveBloom)
                return PrepareConfirmedSleeveDraw(round, before, command, context, economy, sleeveConfig, protectOffTurnThird);

            CheatTransition transition;
            switch (command.Action)
            {
                case RoundCheatAction.SubmitTileMark:
                    transition = CheatSubmission.ApplyTileMark(
                        before,
                        round.Tiles,
                        context,
                        economy,
                        command.Seat,
                        command.RequestId,
                        command.Payload.GroupId!,
                        command.Payload.Tiles);
                    break;
                case RoundCheatAction.SubmitSleeveBloom:
                    // The authoritative bridge freezes the next-wall candidate from the same
                    // read-only map and cheat state it hands to the domain entry. A normal draw
                    // therefore replays an explicit candidate instead of falling back to a
                    // second search; the rinshan path already carries full dead-wall evidence.
                    SleeveBloomActivationInput activationInput =
                        context.LastDrawKind == SleeveBloomDrawKind.Normal
                            ? SleeveBloomActivationInput.FromAuthoritativeState(
                                round.Tiles,
                                before.SleeveBloom,
                                protectOffTurnThird)
                            : SleeveBloomActivationInput.Unspecified;
                    transition = CheatSubmission.ActivateSleeveBloomWithFrozenInput(
                        before,
                        round.Tiles,
                        context,
                        economy,
                        sleeveConfig,
                        command.Seat,
                        command.RequestId,
                        activationInput,
                        protectOffTurnThird);
                    break;
                case RoundCheatAction.SubmitSleeveBloomChoice:
                    transition = CheatSubmission.ChooseSleeveBloom(
                        before,
                        round.Tiles,
                        context,
                        command.Seat,
                        command.Payload.OfferId!,
                        command.Payload.Keep!.Value,
                        protectOffTurnThird);
                    break;
                case RoundCheatAction.SubmitSleeveBloomOffTurn:
                    transition = CheatSubmission.ActivateOffTurnSleeveBloom(
                        before,
                        round.Tiles,
                        context,
                        economy,
                        sleeveConfig,
                        command.Seat,
                        command.RequestId,
                        command.Payload.WindowId!,
                        protectOffTurnThird);
                    break;
                case RoundCheatAction.SubmitSleeveBloomOffTurnChoice:
                    transition = CheatSubmission.ChooseOffTurnSleeveBloom(
                        before,
                        round.Tiles,
                        context,
                        command.Seat,
                        command.Payload.OfferId!,
                        command.Payload.Keep!.Value);
                    break;
                case RoundCheatAction.SubmitBeamSwap:
                    transition = CheatSubmission.ActivateBeamSwap(
                        before,
                        round.Tiles,
                        context,
                        economy,
                        sleeveConfig,
                        command.RequestId,
                        command.Seat,
                        protectOffTurnThird);
                    break;
                case RoundCheatAction.SubmitBeamSwapChoice:
                    transition = CheatSubmission.ChooseBeamSwap(
                        before,
                        round.Tiles,
                        context,
                        command.Seat,
                        command.Payload.OfferId!,
                        command.Payload.Action!.Value,
                        command.Payload.HandTile,
                        command.Payload.TargetSlot,
                        command.Payload.CandidateIndex,
                        command.Payload.CandidateId);
                    break;
                case RoundCheatAction.ArmDrawCheat:
                    transition = CheatSubmission.ArmDrawCheat(
                        before,
                        context,
                        economy,
                        command.Seat,
                        command.Payload.ArmKind!.Value,
                        command.Payload.ExpectedArmRevision,
                        command.Payload.ExpectedTargetDrawOrdinal,
                        requireConcurrencyFences: requireArmConcurrencyFences);
                    break;
                default:
                    return RoundCheatPreparation.Rejected(
                        RoundCheatErrorCode.InvalidCommand,
                        CheatErrorCode.None,
                        "Unsupported cheat action " + command.Action + ".");
            }

            return Materialize(round, before, command, context, transition);
        }

        private static RoundCheatPreparation PrepareConfirmedSleeveDraw(
            RoundStateMachine round,
            CheatState cheat,
            RoundCheatCommand command,
            CheatTurnContext context,
            CheatEconomyConfig economy,
            SleeveBloomConfig config,
            bool protectOffTurnThird)
        {
            if (round.Phase != RoundPhase.Draw && round.Phase != RoundPhase.KanDraw)
                return RoundCheatPreparation.Rejected(RoundCheatErrorCode.CheatRejected, CheatErrorCode.WrongPhase,
                    "Sleeve bloom must be confirmed before the draw.");

            RoundPreparation draw = round.Prepare(RoundCommand.Draw(round.RoundId, command.Seat), cheat.SleeveBloom.IsProtectedTile);
            if (!draw.IsReady)
                return RoundCheatPreparation.Rejected(RoundCheatErrorCode.CheatRejected, CheatErrorCode.WrongPhase, draw.Error!.Message);

            RoundStateMachine drawn = draw.Change!.NextState;
            var drawnContext = new CheatTurnContext(command.Seat, drawn.Phase, false, drawn.RiichiDeclared,
                CountDrawTurns(drawn), drawn.RoundId, context.RoundOrdinal, CheatSubmission.DrawKindOf(drawn.Tiles),
                context.NowMillis, context.BootId);
            CheatTransition activation = CheatSubmission.ActivateSleeveBloomWithFrozenInput(
                cheat, drawn.Tiles, drawnContext, economy, config, command.Seat, command.RequestId,
                SleeveBloomActivationInput.Unspecified, protectOffTurnThird, confirmedDraw: true);
            if (!activation.Success)
            {
                if (activation.Error == CheatErrorCode.NoWallCandidate || activation.Error == CheatErrorCode.InsufficientFunds)
                    return RoundCheatPreparation.Ready(new RoundCheatChange(draw.Change, cheat, Array.Empty<RoundCheatEvent>(),
                        true, CheatErrorCode.None, string.Empty));

                return RoundCheatPreparation.Rejected(RoundCheatErrorCode.CheatRejected, activation.Error, activation.Message!);
            }

            var events = new List<RoundEvent>(draw.Change.AddedEvents)
            {
                new RoundEvent(RoundEventType.CheatApplied, 0, command.Seat, null, "SubmitSleeveBloom:OK")
            };
            RoundPreparation composed = round.PrepareCheatComposed(drawn.Tiles, drawn.Phase, command.Seat, null, events);
            var privateEvents = new List<RoundCheatEvent>(activation.Events.Count);
            foreach (CheatEvent value in activation.Events) privateEvents.Add(Wrap(value, command, cheat, drawnContext));
            return RoundCheatPreparation.Ready(new RoundCheatChange(composed.Change!, activation.State!, privateEvents,
                true, CheatErrorCode.None, string.Empty));
        }

        /// <summary>
        /// Composes a normal discard with the delivery of the next seat's locked reservation.
        /// The round stays in DRAW long enough for the real P1.4 delivery to run, then the
        /// discard and the delivered TileDrawn event are committed as one version step. A late
        /// off-turn offer is first settled as FIRST (V4 settle-before-draw), and the discarder's
        /// new off-turn window is opened in the same candidate.
        /// </summary>
        public static RoundCheatPreparation PrepareDiscardDelivery(
            RoundStateMachine round,
            CheatState? cheat,
            RoundCommand discardCommand,
            long nowMillis)
        {
            if (round == null) throw new ArgumentNullException(nameof(round));
            if (discardCommand == null) throw new ArgumentNullException(nameof(discardCommand));
            if (discardCommand.Action != RoundActionKind.DiscardTile)
            {
                return RoundCheatPreparation.Rejected(
                    RoundCheatErrorCode.InvalidCommand,
                    CheatErrorCode.None,
                    "The discard-delivery bridge requires a DiscardTile command.");
            }

            if (cheat == null)
            {
                return RoundCheatPreparation.Rejected(
                    RoundCheatErrorCode.NotConfigured,
                    CheatErrorCode.None,
                    "Cheat execution is not configured.");
            }

            if (!discardCommand.Tile.HasValue)
            {
                return RoundCheatPreparation.Rejected(
                    RoundCheatErrorCode.InvalidCommand,
                    CheatErrorCode.None,
                    "The discard command has no physical tile.");
            }

            if (discardCommand.EligibleSeats != null && discardCommand.EligibleSeats.Count > 0)
            {
                return RoundCheatPreparation.Rejected(
                    RoundCheatErrorCode.InvalidCommand,
                    CheatErrorCode.None,
                    "Reservation delivery is only composed with a discard that opens no response window.");
            }

            RoundPreparation suppressed = round.PrepareDiscardSuppressed(discardCommand);
            if (!suppressed.IsReady)
            {
                return RoundCheatPreparation.Rejected(
                    RoundCheatErrorCode.ContextMismatch,
                    CheatErrorCode.None,
                    suppressed.Error!.Message);
            }

            RoundStateMachine drawState = suppressed.Change!.NextState;
            int nextSeat = drawState.CurrentSeat;
            CheatState current = cheat;
            var events = new List<RoundCheatEvent>();
            CheatTurnContext discardContext = BuildDeliveryContext(drawState, round, current, nowMillis);
            if (current.SleeveBloom.ImmediateOffer?.Seat == discardCommand.Seat)
            {
                CheatTransition expired = CheatSubmission.ExpireSleeveBloomImmediate(
                    current,
                    discardContext,
                    discardCommand.Seat);
                if (!expired.Changed || expired.State == null)
                {
                    return RoundCheatPreparation.Rejected(
                        RoundCheatErrorCode.CheatRejected,
                        expired.Error,
                        expired.Message ?? "The immediate offer did not settle.");
                }

                current = expired.State;
                for (int i = 0; i < expired.Events.Count; i++)
                {
                    events.Add(Wrap(expired.Events[i], command: null, cheat, discardContext));
                }
            }

            if (current.BeamSwap.Offer?.Seat == discardCommand.Seat)
            {
                CheatTransition expired = CheatSubmission.ExpireBeamSwap(
                    current,
                    discardContext,
                    discardCommand.Seat);
                if (!expired.Changed || expired.State == null)
                {
                    return RoundCheatPreparation.Rejected(
                        RoundCheatErrorCode.CheatRejected,
                        expired.Error,
                        expired.Message ?? "The beam swap offer did not settle.");
                }

                current = expired.State;
                for (int i = 0; i < expired.Events.Count; i++)
                {
                    events.Add(Wrap(expired.Events[i], command: null, cheat, discardContext));
                }
            }

            if (drawState.IsFourWindsPending)
            {
                return RoundCheatPreparation.Ready(new RoundCheatChange(
                    suppressed.Change, current, events, accepted: true, CheatErrorCode.None, string.Empty));
            }

            CheatTransition settled = CheatSubmission.SettleOffTurnForDraw(current, nextSeat);
            if (settled.State != null && settled.Changed)
            {
                current = settled.State;
                for (int i = 0; i < settled.Events.Count; i++)
                {
                    events.Add(Wrap(settled.Events[i], command: null, cheat, BuildDeliveryContext(
                        drawState,
                        round,
                        current,
                        nowMillis)));
                }
            }

            int turn = CountDrawTurns(round);
            CheatTurnContext deliveryContext = BuildDeliveryContext(drawState, round, current, nowMillis);
            CheatTransition delivery = CheatSubmission.DeliverSleeveBloomReservation(
                current,
                drawState.Tiles,
                deliveryContext,
                nextSeat);
            if (!delivery.Success || delivery.State == null || delivery.Map == null)
            {
                return RoundCheatPreparation.Rejected(
                    RoundCheatErrorCode.CheatRejected,
                    delivery.Error,
                    delivery.Message ?? "Reservation delivery failed.");
            }

            SleeveBloomReservation? reservation = cheat.SleeveBloom.ReservationFor(nextSeat);
            TileId delivered = reservation?.Tile ?? delivery.Map.DrawnTile!.Value.Tile;
            var added = new List<RoundEvent>(suppressed.Change.AddedEvents);
            added.Add(new RoundEvent(RoundEventType.TileDrawn, 0, nextSeat, delivered, null));
            RoundPreparation composed = round.PrepareCheatComposed(
                delivery.Map,
                RoundPhase.CheatWindow,
                nextSeat,
                null,
                added);
            if (!composed.IsReady)
            {
                return RoundCheatPreparation.Rejected(
                    RoundCheatErrorCode.ContextMismatch,
                    delivery.Error,
                    composed.Error!.Message);
            }

            for (int i = 0; i < delivery.Events.Count; i++)
            {
                events.Add(Wrap(delivery.Events[i], command: null, cheat, deliveryContext));
            }

            CheatState nextCheat = delivery.State;
            if (nextSeat != discardCommand.Seat)
            {
                nextCheat = nextCheat.WithSleeveBloom(
                    nextCheat.SleeveBloom.WithOpenedWindow(discardCommand.Seat, turn, out _));
            }

            return RoundCheatPreparation.Ready(new RoundCheatChange(
                composed.Change!,
                nextCheat,
                events,
                accepted: true,
                CheatErrorCode.None,
                string.Empty));
        }

        private static CheatTurnContext BuildDeliveryContext(
            RoundStateMachine drawState,
            RoundStateMachine source,
            CheatState cheat,
            long nowMillis)
        {
            return new CheatTurnContext(
                drawState.CurrentSeat,
                drawState.Phase,
                false,
                drawState.RiichiDeclared,
                CountDrawTurns(source),
                source.RoundId,
                cheat.TileMarks.DealtRoundOrdinal,
                SleeveBloomDrawKind.Normal,
                nowMillis);
        }

        private static int CountDrawTurns(RoundStateMachine round)
        {
            int turns = 0;
            for (int i = 0; i < round.Events.Count; i++)
            {
                RoundEventType type = round.Events[i].Type;
                if (type == RoundEventType.TileDrawn || type == RoundEventType.RinshanDrawn)
                {
                    turns++;
                }
            }

            return turns;
        }

        /// <summary>
        /// Applies one normal round command while settling a pending immediate/beam offer owned
        /// by the acting seat in the same version step. V4 has no choice-less offer survival:
        /// a discard/riichi/terminal/other decisive command forces the existing P1.4 fallback
        /// (FIRST / KEEP_ORIGINAL) before the round advances, and the offer-cleared state is
        /// committed with the round event batch.
        /// </summary>
        public static RoundCheatPreparation PrepareCommandWithOfferSettlement(
            RoundStateMachine round,
            CheatState? cheat,
            RoundCommand command,
            CheatTurnContext context,
            Func<TileId, bool>? isProtectedWallTile,
            bool openDiscardWindow,
            Func<int, bool>? deferAutomaticDraw = null)
        {
            if (round == null) throw new ArgumentNullException(nameof(round));
            if (command == null) throw new ArgumentNullException(nameof(command));
            if (context == null) throw new ArgumentNullException(nameof(context));
            if (cheat == null)
            {
                return RoundCheatPreparation.Rejected(
                    RoundCheatErrorCode.NotConfigured,
                    CheatErrorCode.None,
                    "Cheat execution is not configured.");
            }

            RoundPreparation prepared = round.Prepare(command, isProtectedWallTile, deferAutomaticDraw);
            if (!prepared.IsReady)
            {
                return RoundCheatPreparation.Rejected(
                    RoundCheatErrorCode.ContextMismatch,
                    CheatErrorCode.None,
                    prepared.Error!.Message);
            }

            CheatState current = cheat;
            var events = new List<RoundCheatEvent>();
            if (current.SleeveBloom.ImmediateOffer?.Seat == command.Seat)
            {
                CheatTransition expired = CheatSubmission.ExpireSleeveBloomImmediate(current, context, command.Seat);
                if (!expired.Changed || expired.State == null)
                {
                    return RoundCheatPreparation.Rejected(
                        RoundCheatErrorCode.CheatRejected,
                        expired.Error,
                        expired.Message ?? "The immediate offer did not settle.");
                }

                current = expired.State;
                for (int i = 0; i < expired.Events.Count; i++)
                {
                    events.Add(Wrap(expired.Events[i], command: null, cheat, context));
                }
            }

            if (current.BeamSwap.Offer?.Seat == command.Seat)
            {
                CheatTransition expired = CheatSubmission.ExpireBeamSwap(current, context, command.Seat);
                if (!expired.Changed || expired.State == null)
                {
                    return RoundCheatPreparation.Rejected(
                        RoundCheatErrorCode.CheatRejected,
                        expired.Error,
                        expired.Message ?? "The beam swap offer did not settle.");
                }

                current = expired.State;
                for (int i = 0; i < expired.Events.Count; i++)
                {
                    events.Add(Wrap(expired.Events[i], command: null, cheat, context));
                }
            }

            if (openDiscardWindow)
            {
                current = current.WithSleeveBloom(
                    current.SleeveBloom.WithOpenedWindow(command.Seat, CountDrawTurns(round), out _));
            }

            if (deferAutomaticDraw != null &&
                prepared.Change!.NextState.Phase == RoundPhase.Draw &&
                !prepared.Change.NextState.IsFourWindsPending)
            {
                int drawSeat = prepared.Change.NextState.CurrentSeat;
                if (current.SleeveBloom.ReservationFor(drawSeat) != null ||
                    current.SleeveBloom.OffTurnOfferFor(drawSeat) != null)
                {
                    RoundCheatPreparation delivery = PrepareDeferredDrawDelivery(
                        round,
                        prepared.Change,
                        current,
                        context.NowMillis);
                    if (!delivery.IsReady)
                    {
                        return delivery;
                    }

                    var combined = new List<RoundCheatEvent>(events);
                    for (int i = 0; i < delivery.Change!.Events.Count; i++)
                    {
                        combined.Add(delivery.Change.Events[i]);
                    }

                    return RoundCheatPreparation.Ready(new RoundCheatChange(
                        delivery.Change.RoundChange,
                        delivery.Change.CheatState,
                        combined,
                        accepted: true,
                        CheatErrorCode.None,
                        string.Empty));
                }
            }

            return RoundCheatPreparation.Ready(new RoundCheatChange(
                prepared.Change!,
                current,
                events,
                accepted: true,
                CheatErrorCode.None,
                string.Empty));
        }

        /// <summary>
        /// Composes a deferred automatic draw (response Pass / riichi / other non-discard source)
        /// with the owner's locked reservation. The round was prepared in DRAW without drawing;
        /// delivery runs on that map and the public TileDrawn plus private delivery event are
        /// committed in the same version step as the triggering command.
        /// </summary>
        public static RoundCheatPreparation PrepareDeferredDrawDelivery(
            RoundStateMachine source,
            RoundChange deferred,
            CheatState? cheat,
            long nowMillis)
        {
            if (source == null) throw new ArgumentNullException(nameof(source));
            if (deferred == null) throw new ArgumentNullException(nameof(deferred));
            if (cheat == null)
            {
                return RoundCheatPreparation.Rejected(
                    RoundCheatErrorCode.NotConfigured,
                    CheatErrorCode.None,
                    "Cheat execution is not configured.");
            }

            RoundStateMachine drawState = deferred.NextState;
            if (drawState.Phase != RoundPhase.Draw || drawState.IsFourWindsPending)
            {
                return RoundCheatPreparation.Rejected(
                    RoundCheatErrorCode.ContextMismatch,
                    CheatErrorCode.None,
                    "Deferred delivery requires the DRAW phase.");
            }

            int seat = drawState.CurrentSeat;
            CheatTurnContext context = BuildDeliveryContext(drawState, source, cheat, nowMillis);
            CheatState current = cheat;
            var events = new List<RoundCheatEvent>();
            CheatTransition settled = CheatSubmission.SettleOffTurnForDraw(current, seat);
            if (settled.State != null && settled.Changed)
            {
                current = settled.State;
                for (int i = 0; i < settled.Events.Count; i++)
                {
                    events.Add(Wrap(settled.Events[i], command: null, cheat, context));
                }
            }

            CheatTransition delivery = CheatSubmission.DeliverSleeveBloomReservation(
                current,
                drawState.Tiles,
                context,
                seat);
            if (!delivery.Success || delivery.State == null || delivery.Map == null)
            {
                return RoundCheatPreparation.Rejected(
                    RoundCheatErrorCode.CheatRejected,
                    delivery.Error,
                    delivery.Message ?? "Reservation delivery failed.");
            }

            SleeveBloomReservation? reservation = cheat.SleeveBloom.ReservationFor(seat);
            TileId delivered = reservation?.Tile ?? delivery.Map.DrawnTile!.Value.Tile;
            var added = new List<RoundEvent>(deferred.AddedEvents);
            added.Add(new RoundEvent(RoundEventType.TileDrawn, 0, seat, delivered, null));
            RoundPreparation composed = source.PrepareCheatComposed(
                delivery.Map,
                RoundPhase.CheatWindow,
                seat,
                null,
                added);
            if (!composed.IsReady)
            {
                return RoundCheatPreparation.Rejected(
                    RoundCheatErrorCode.ContextMismatch,
                    delivery.Error,
                    composed.Error!.Message);
            }

            for (int i = 0; i < delivery.Events.Count; i++)
            {
                events.Add(Wrap(delivery.Events[i], command: null, cheat, context));
            }

            return RoundCheatPreparation.Ready(new RoundCheatChange(
                composed.Change!,
                delivery.State,
                events,
                accepted: true,
                CheatErrorCode.None,
                string.Empty));
        }

        /// <summary>Pure next-normal-draw bridge. An outstanding off-turn offer is first settled as a
        /// FIRST reservation (V4 settleSleeveBloomOfferForDraw) and that reservation is then
        /// delivered as the real draw; both changes and the public TileDrawn event are one
        /// candidate. No charge is repeated at delivery.
        /// </summary>
        public static RoundCheatPreparation PrepareReservationDraw(
            RoundStateMachine round,
            CheatState? cheat,
            CheatTurnContext context,
            int seat)
        {
            if (round == null) throw new ArgumentNullException(nameof(round));
            if (context == null) throw new ArgumentNullException(nameof(context));
            if (cheat == null)
            {
                return RoundCheatPreparation.Rejected(
                    RoundCheatErrorCode.NotConfigured,
                    CheatErrorCode.None,
                    "Cheat execution is not configured.");
            }

            if (round.IsFinished || round.IsFourKansPending || round.IsFourWindsPending)
            {
                return RoundCheatPreparation.Rejected(
                    RoundCheatErrorCode.RoundFinished,
                    CheatErrorCode.None,
                    round.IsFourKansPending
                        ? "Four-kans abortive draw is pending; no cheat commands are allowed."
                        : round.IsFourWindsPending
                            ? "Four-winds abortive draw is pending; no cheat commands are allowed."
                            : "The round is already finished.");
            }

            if (context.RoundId != round.RoundId ||
                context.CurrentPlayer != round.CurrentSeat ||
                context.Phase != round.Phase ||
                context.ResponseWindowOpen != (round.Window != null))
            {
                return RoundCheatPreparation.Rejected(
                    RoundCheatErrorCode.ContextMismatch,
                    CheatErrorCode.None,
                    "The cheat context does not match the authoritative round.");
            }

            if (round.IsFourWindsPending)
            {
                return RoundCheatPreparation.Rejected(
                    RoundCheatErrorCode.ContextMismatch, CheatErrorCode.None, "Four winds is pending settlement.");
            }

            CheatState current = cheat;
            var events = new List<RoundCheatEvent>();
            CheatTransition settled = CheatSubmission.SettleOffTurnForDraw(current, seat);
            if (settled.State != null && settled.Changed)
            {
                current = settled.State;
                for (int i = 0; i < settled.Events.Count; i++)
                {
                    events.Add(Wrap(settled.Events[i], command: null, cheat, context));
                }
            }

            CheatTransition delivery = CheatSubmission.DeliverSleeveBloomReservation(
                current,
                round.Tiles,
                context,
                seat);
            if (!delivery.Success || delivery.State == null || delivery.Map == null)
            {
                if (events.Count > 0)
                {
                    // The settle already changed the aggregate. Persist it as a rejected-with-
                    // state candidate rather than dropping it; the next draw can deliver.
                    RoundPreparation settledRound = round.PrepareCheatBridge(
                        round.Tiles,
                        round.Phase,
                        round.CurrentSeat,
                        round.Window,
                        RoundEventType.CheatApplied,
                        seat,
                        null,
                        "RESERVATION_SETTLE_ONLY:" + delivery.Error);
                    if (!settledRound.IsReady)
                    {
                        return RoundCheatPreparation.Rejected(
                            RoundCheatErrorCode.ContextMismatch,
                            delivery.Error,
                            settledRound.Error!.Message);
                    }

                    return RoundCheatPreparation.Ready(new RoundCheatChange(
                        settledRound.Change!,
                        current,
                        events,
                        accepted: false,
                        delivery.Error,
                        delivery.Message ?? string.Empty));
                }

                return RoundCheatPreparation.Rejected(
                    RoundCheatErrorCode.CheatRejected,
                    delivery.Error,
                    delivery.Message ?? "Reservation delivery failed.");
            }

            SleeveBloomReservation? reservation = cheat.SleeveBloom.ReservationFor(seat);
            TileId delivered = reservation?.Tile ?? delivery.Map.DrawnTile!.Value.Tile;
            RoundPreparation prepared = round.PrepareCheatBridge(
                delivery.Map,
                RoundPhase.CheatWindow,
                seat,
                null,
                RoundEventType.TileDrawn,
                seat,
                delivered,
                string.Empty);
            if (!prepared.IsReady)
            {
                return RoundCheatPreparation.Rejected(
                    RoundCheatErrorCode.ContextMismatch,
                    delivery.Error,
                    prepared.Error!.Message);
            }

            for (int i = 0; i < delivery.Events.Count; i++)
            {
                events.Add(Wrap(delivery.Events[i], command: null, current, context));
            }

            return RoundCheatPreparation.Ready(new RoundCheatChange(
                prepared.Change!,
                delivery.State,
                events,
                accepted: true,
                CheatErrorCode.None,
                string.Empty));
        }

        /// <summary>Authority sweep: settles every off-turn offer past its deadline as FIRST.</summary>
        public static RoundCheatPreparation ExpireOffTurn(
            RoundStateMachine round,
            CheatState? cheat,
            CheatTurnContext context,
            Func<SleeveBloomOffer, bool>? forceExpire = null)
        {
            if (round == null) throw new ArgumentNullException(nameof(round));
            if (context == null) throw new ArgumentNullException(nameof(context));
            if (cheat == null)
            {
                return RoundCheatPreparation.Rejected(
                    RoundCheatErrorCode.NotConfigured,
                    CheatErrorCode.None,
                    "Cheat execution is not configured.");
            }

            CheatTransition transition = CheatSubmission.ExpireOffTurnSleeveBlooms(cheat, context, forceExpire);
            return Materialize(round, cheat, command: null, context, transition);
        }

        /// <summary>Timeout fallback for the immediate sleeve bloom offer: forced FIRST.</summary>
        public static RoundCheatPreparation ExpireImmediate(
            RoundStateMachine round,
            CheatState? cheat,
            CheatTurnContext context,
            int seat)
        {
            if (round == null) throw new ArgumentNullException(nameof(round));
            if (context == null) throw new ArgumentNullException(nameof(context));
            if (cheat == null)
            {
                return RoundCheatPreparation.Rejected(
                    RoundCheatErrorCode.NotConfigured,
                    CheatErrorCode.None,
                    "Cheat execution is not configured.");
            }

            CheatTransition transition = CheatSubmission.ExpireSleeveBloomImmediate(cheat, context, seat);
            return Materialize(round, cheat, command: null, context, transition);
        }

        /// <summary>Timeout fallback for the beam swap offer: forced KEEP_ORIGINAL.</summary>
        public static RoundCheatPreparation ExpireBeamSwap(
            RoundStateMachine round,
            CheatState? cheat,
            CheatTurnContext context,
            int seat)
        {
            if (round == null) throw new ArgumentNullException(nameof(round));
            if (context == null) throw new ArgumentNullException(nameof(context));
            if (cheat == null)
            {
                return RoundCheatPreparation.Rejected(
                    RoundCheatErrorCode.NotConfigured,
                    CheatErrorCode.None,
                    "Cheat execution is not configured.");
            }

            CheatTransition transition = CheatSubmission.ExpireBeamSwap(cheat, context, seat);
            return Materialize(round, cheat, command: null, context, transition);
        }

        /// <summary>
        /// Runtime arming atomic post-command evaluator: handles riichi BeamSwap disarming,
        /// round-end / four-winds / four-kans arming cleanup, and Normal / Rinshan draw triggers
        /// in the exact same commit step as the round transition.
        /// </summary>
        public static RoundCheatPreparation? EvaluatePostRoundTransition(
            RoundStateMachine priorRound,
            RoundChange roundChange,
            CheatState? cheat,
            RoundCommand command,
            CheatTurnContext preContext,
            CheatEconomyConfig economy,
            SleeveBloomConfig sleeveConfig)
        {
            if (priorRound == null) throw new ArgumentNullException(nameof(priorRound));
            if (roundChange == null) throw new ArgumentNullException(nameof(roundChange));
            if (command == null) throw new ArgumentNullException(nameof(command));
            if (preContext == null) throw new ArgumentNullException(nameof(preContext));
            if (economy == null) throw new ArgumentNullException(nameof(economy));
            if (sleeveConfig == null) throw new ArgumentNullException(nameof(sleeveConfig));

            if (cheat == null || cheat.LifecycleMode != CheatLifecycleMode.RuntimeArming)
            {
                return null;
            }

            RoundStateMachine nextState = roundChange.NextState;
            CheatState current = cheat;
            var privateEvents = new List<RoundCheatEvent>();

            if (command.Action == RoundActionKind.DeclareRiichi &&
                nextState.RiichiDeclared[command.Seat] &&
                current.Arming.ArmedKind(command.Seat) == ArmedDrawCheatKind.BeamSwap)
            {
                DrawCheatArmingState cleared = current.Arming.WithClearedSeat(command.Seat, CheatSkipReasons.RiichiLocked);
                current = current.WithArming(cleared);
                privateEvents.Add(Wrap(
                    CheatEvent.DrawCheatArmingChanged(command.Seat, ArmedDrawCheatKind.None, cleared.ArmRevision(command.Seat), CheatSkipReasons.RiichiLocked),
                    command: null,
                    cheat,
                    preContext));
            }

            if (nextState.IsFinished || nextState.IsFourWindsPending || nextState.IsFourKansPending)
            {
                string clearReason = nextState.IsFourKansPending ? CheatSkipReasons.FourKansAbort : CheatSkipReasons.RoundEnded;
                DrawCheatArmingState cleared = current.Arming.WithClearedAll(clearReason);
                if (!ReferenceEquals(cleared, current.Arming))
                {
                    for (int seat = 0; seat < 4; seat++)
                    {
                        if (current.Arming.ArmedKind(seat) != ArmedDrawCheatKind.None)
                        {
                            privateEvents.Add(Wrap(
                                CheatEvent.DrawCheatArmingChanged(seat, ArmedDrawCheatKind.None, cleared.ArmRevision(seat), clearReason),
                                command: null,
                                cheat,
                                preContext));
                        }
                    }

                    current = current.WithArming(cleared);
                }
            }
            else
            {
                int drawingSeat = -1;
                for (int i = roundChange.AddedEvents.Count - 1; i >= 0; i--)
                {
                    RoundEvent ev = roundChange.AddedEvents[i];
                    if (ev.Type == RoundEventType.TileDrawn || ev.Type == RoundEventType.RinshanDrawn)
                    {
                        drawingSeat = ev.Seat;
                        break;
                    }
                }

                if (drawingSeat >= 0)
                {
                    CheatTurnContext postDrawContext = BuildPostDrawContext(nextState, current, preContext);
                    CheatTransition triggered = CheatSubmission.EvaluateArmedDrawTrigger(
                        current,
                        nextState.Tiles,
                        postDrawContext,
                        economy,
                        sleeveConfig,
                        drawingSeat);
                    if (triggered.Changed && triggered.State != null)
                    {
                        current = triggered.State;
                        for (int i = 0; i < triggered.Events.Count; i++)
                        {
                            privateEvents.Add(Wrap(triggered.Events[i], command: null, cheat, postDrawContext));
                        }
                    }
                }
            }

            if (ReferenceEquals(current, cheat) && privateEvents.Count == 0)
            {
                return null;
            }

            return RoundCheatPreparation.Ready(new RoundCheatChange(
                roundChange,
                current,
                privateEvents,
                accepted: true,
                CheatErrorCode.None,
                string.Empty));
        }

        /// <summary>
        /// Runtime arming offer timeout: settles pending SleeveBloom (FIRST) or BeamSwap (KEEP_ORIGINAL)
        /// without refund AND immediately tsumogiri-discards the drawn tile in the same atomic commit,
        /// preserving response windows and evaluating any resulting next-seat armed draw.
        /// </summary>
        public static RoundCheatPreparation PrepareOfferTimeoutAndTsumogiri(
            RoundStateMachine round,
            CheatState? cheat,
            CheatTurnContext context,
            CheatEconomyConfig economy,
            SleeveBloomConfig sleeveConfig,
            int seat,
            IReadOnlyList<int>? discardEligibleSeats)
        {
            if (round == null) throw new ArgumentNullException(nameof(round));
            if (context == null) throw new ArgumentNullException(nameof(context));
            if (economy == null) throw new ArgumentNullException(nameof(economy));
            if (sleeveConfig == null) throw new ArgumentNullException(nameof(sleeveConfig));
            if (cheat == null)
            {
                return RoundCheatPreparation.Rejected(
                    RoundCheatErrorCode.NotConfigured,
                    CheatErrorCode.None,
                    "Cheat execution is not configured.");
            }

            if (seat < 0 || seat > 3)
            {
                return RoundCheatPreparation.Rejected(
                    RoundCheatErrorCode.InvalidCommand,
                    CheatErrorCode.InvalidSeat,
                    "Seat must be 0..3.");
            }

            if (!round.Tiles.DrawnTile.HasValue || round.Tiles.DrawnTile.Value.Seat != seat)
            {
                return RoundCheatPreparation.Rejected(
                    RoundCheatErrorCode.ContextMismatch,
                    CheatErrorCode.NoDrawnTile,
                    "Timed out offer seat has no tracked drawn tile.");
            }

            CheatState afterSettle = cheat;
            var privateEvents = new List<RoundCheatEvent>();
            if (afterSettle.SleeveBloom.ImmediateOffer?.Seat == seat)
            {
                CheatTransition expired = CheatSubmission.ExpireSleeveBloomImmediate(afterSettle, context, seat);
                if (!expired.Changed || expired.State == null)
                {
                    return RoundCheatPreparation.Rejected(
                        RoundCheatErrorCode.CheatRejected,
                        expired.Error,
                        expired.Message ?? "The immediate sleeve bloom offer did not expire.");
                }

                afterSettle = expired.State;
                for (int i = 0; i < expired.Events.Count; i++)
                {
                    privateEvents.Add(Wrap(expired.Events[i], command: null, cheat, context));
                }
            }
            else if (afterSettle.BeamSwap.Offer?.Seat == seat)
            {
                CheatTransition expired = CheatSubmission.ExpireBeamSwap(afterSettle, context, seat);
                if (!expired.Changed || expired.State == null)
                {
                    return RoundCheatPreparation.Rejected(
                        RoundCheatErrorCode.CheatRejected,
                        expired.Error,
                        expired.Message ?? "The beam swap offer did not expire.");
                }

                afterSettle = expired.State;
                for (int i = 0; i < expired.Events.Count; i++)
                {
                    privateEvents.Add(Wrap(expired.Events[i], command: null, cheat, context));
                }
            }
            else
            {
                return RoundCheatPreparation.Rejected(
                    RoundCheatErrorCode.CheatRejected,
                    CheatErrorCode.NoPendingOffer,
                    "No pending cheat offer belongs to seat " + seat + ".");
            }

            TileId drawnTile = round.Tiles.DrawnTile.Value.Tile;
            RoundCommand discardCommand = RoundCommand.Discard(round.RoundId, seat, drawnTile, discardEligibleSeats);
            RoundPreparation preparedDiscard = round.Prepare(discardCommand);
            if (!preparedDiscard.IsReady)
            {
                return RoundCheatPreparation.Rejected(
                    RoundCheatErrorCode.ContextMismatch,
                    CheatErrorCode.WrongPhase,
                    preparedDiscard.Error!.Message);
            }

            RoundChange roundChange = preparedDiscard.Change!;
            RoundCheatPreparation? postEval = EvaluatePostRoundTransition(
                round,
                roundChange,
                afterSettle,
                discardCommand,
                context,
                economy,
                sleeveConfig);
            CheatState finalCheat = postEval?.Change?.CheatState ?? afterSettle;
            if (postEval?.Change != null)
            {
                for (int i = 0; i < postEval.Change.Events.Count; i++)
                {
                    privateEvents.Add(postEval.Change.Events[i]);
                }
            }

            return RoundCheatPreparation.Ready(new RoundCheatChange(
                roundChange,
                finalCheat,
                privateEvents,
                accepted: true,
                CheatErrorCode.None,
                string.Empty));
        }

        private static CheatTurnContext BuildPostDrawContext(
            RoundStateMachine nextState,
            CheatState cheat,
            CheatTurnContext prior) =>
            new CheatTurnContext(
                nextState.CurrentSeat,
                nextState.Phase,
                nextState.Window != null,
                nextState.RiichiDeclared,
                CountDrawTurns(nextState),
                nextState.RoundId,
                cheat.TileMarks.DealtRoundOrdinal,
                CheatSubmission.DrawKindOf(nextState.Tiles),
                prior.NowMillis,
                prior.BootId);

        private static RoundCheatPreparation? Guard(
            RoundStateMachine round,
            CheatState? cheat,
            RoundCheatCommand command,
            CheatTurnContext context)
        {
            if (cheat == null)
            {
                return RoundCheatPreparation.Rejected(
                    RoundCheatErrorCode.NotConfigured,
                    CheatErrorCode.None,
                    "Cheat execution is not configured.");
            }

            if (round.IsFinished || round.IsFourKansPending || round.IsFourWindsPending)
            {
                return RoundCheatPreparation.Rejected(
                    RoundCheatErrorCode.RoundFinished,
                    CheatErrorCode.None,
                    round.IsFourKansPending
                        ? "Four-kans abortive draw is pending; no cheat commands are allowed."
                        : round.IsFourWindsPending
                            ? "Four-winds abortive draw is pending; no cheat commands are allowed."
                            : "The round is already finished.");
            }

            if (!string.Equals(command.RoundId, round.RoundId, StringComparison.Ordinal))
            {
                return RoundCheatPreparation.Rejected(
                    RoundCheatErrorCode.RoundMismatch,
                    CheatErrorCode.None,
                    "Command round '" + command.RoundId + "' does not match '" + round.RoundId + "'.");
            }

            if (!string.Equals(context.RoundId, round.RoundId, StringComparison.Ordinal) ||
                context.CurrentPlayer != round.CurrentSeat ||
                context.Phase != round.Phase ||
                context.ResponseWindowOpen != (round.Window != null) ||
                context.RoundOrdinal != cheat.TileMarks.DealtRoundOrdinal)
            {
                return RoundCheatPreparation.Rejected(
                    RoundCheatErrorCode.ContextMismatch,
                    CheatErrorCode.None,
                    "The cheat context does not match the authoritative round/cheat state.");
            }

            for (int seat = 0; seat < 4; seat++)
            {
                if (context.RiichiDeclared(seat) != round.RiichiDeclared[seat])
                {
                    return RoundCheatPreparation.Rejected(
                        RoundCheatErrorCode.ContextMismatch,
                        CheatErrorCode.None,
                        "The cheat context riichi flags do not match the authoritative round.");
                }
            }

            return null;
        }

        private static RoundCheatPreparation Materialize(
            RoundStateMachine round,
            CheatState before,
            RoundCheatCommand? command,
            CheatTurnContext context,
            CheatTransition transition)
        {
            if (transition.State == null)
            {
                if (!transition.Success && !transition.Changed)
                {
                    return RoundCheatPreparation.Rejected(
                        RoundCheatErrorCode.CheatRejected,
                        transition.Error,
                        transition.Message ?? "Cheat transition rejected.");
                }

                return RoundCheatPreparation.Rejected(
                    RoundCheatErrorCode.CheatRejected,
                    transition.Error,
                    transition.Message ?? "Cheat transition produced no state.");
            }

            if (!transition.Changed)
            {
                // Exact Domain replay of the identical request: no version step, no new event,
                // no second charge. The actor returns the original durable receipt.
                return RoundCheatPreparation.Rejected(
                    RoundCheatErrorCode.CheatRejected,
                    CheatErrorCode.None,
                    "CHEAT_REPLAYED");
            }

            TileId? eventTile = null;
            string detail = command == null
                ? "CHEAT_SYSTEM:" + (transition.Success ? "OK" : transition.Error.ToString())
                : command.Action + ":" + (transition.Success ? "OK" : transition.Error.ToString());
            RoundPreparation prepared = round.PrepareCheatBridge(
                transition.Map ?? round.Tiles,
                round.Phase,
                round.CurrentSeat,
                round.Window,
                RoundEventType.CheatApplied,
                command?.Seat ?? -1,
                eventTile,
                detail);
            if (!prepared.IsReady)
            {
                return RoundCheatPreparation.Rejected(
                    RoundCheatErrorCode.ContextMismatch,
                    transition.Error,
                    prepared.Error!.Message);
            }

            var events = new List<RoundCheatEvent>(transition.Events.Count);
            for (int i = 0; i < transition.Events.Count; i++)
            {
                events.Add(Wrap(transition.Events[i], command, before, context));
            }

            return RoundCheatPreparation.Ready(new RoundCheatChange(
                prepared.Change!,
                transition.State,
                events,
                transition.Success,
                transition.Error,
                transition.Message ?? string.Empty));
        }

        private static RoundCheatEvent Wrap(
            CheatEvent value,
            RoundCheatCommand? command,
            CheatState before,
            CheatTurnContext context)
        {
            string? offerId = value.OfferId;
            SleeveBloomKeep? keep = value.Keep;
            BeamSwapAction? action = value.Action;
            TileId? resultTile = null;
            TileId? handTile = null;
            BeamSwapSlot? targetSlot = null;

            if (value.Kind == CheatEventKind.SleeveBloomResolved && offerId != null)
            {
                SleeveBloomOffer? offer = before.SleeveBloom.ImmediateOffer;
                if (offer == null || !string.Equals(offer.OfferId, offerId, StringComparison.Ordinal))
                {
                    for (int i = 0; i < before.SleeveBloom.OffTurnOffers.Count; i++)
                    {
                        if (string.Equals(before.SleeveBloom.OffTurnOffers[i].OfferId, offerId, StringComparison.Ordinal))
                        {
                            offer = before.SleeveBloom.OffTurnOffers[i];
                            break;
                        }
                    }
                }

                if (offer != null)
                {
                    resultTile = keep switch
                    {
                        SleeveBloomKeep.First => offer.FirstTile,
                        SleeveBloomKeep.Second => offer.SecondTile,
                        SleeveBloomKeep.Third => offer.ThirdTile,
                        _ => null
                    };
                }
            }

            if (value.Kind == CheatEventKind.BeamSwapResolved && command != null)
            {
                handTile = command.Payload.HandTile;
                targetSlot = command.Payload.TargetSlot;
            }

            return new RoundCheatEvent(
                value,
                offerId,
                keep,
                action,
                resultTile,
                handTile,
                targetSlot,
                context.TurnNumber);
        }
    }
}
