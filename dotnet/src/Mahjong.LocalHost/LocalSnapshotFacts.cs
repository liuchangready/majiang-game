using System;
using System.Collections.Generic;
using Mahjong.Contracts;
using Mahjong.Domain;
using Mahjong.Domain.Cheat;
using Mahjong.Domain.Stacking;
using Mahjong.TableRuntime;

namespace Mahjong.LocalHost
{
    /// <summary>
    /// Trusted local composition facts. Domain state supplies every modelled value; only the
    /// explicitly unmodelled projection facts are derived here from the committed round/events.
    /// The source never reads the wall order into a projection and never invents a cheat value.
    /// </summary>
    internal sealed class LocalSnapshotFacts : ITableProjectionContextSource
    {
        internal static readonly CheatEconomyConfig CheatEconomy = GameRuleConfig.LegacyLocal.Economy;

        internal static CheatEconomyConfig CreateEconomy(int initialPoints) => new CheatEconomyConfig(
            CheatEconomy.Enabled, initialPoints, CheatEconomy.Costs);

        internal static readonly SleeveBloomConfig SleeveBloom = GameRuleConfig.LegacyLocal.SleeveBloom;

        internal static readonly CheatState InitialCheatState = CheatState.Initialize(CheatEconomy);

        private readonly LocalHostEnvironment _environment;
        private readonly ITableClock _clock;
        private readonly CheatState _initialCheatState;

        internal Func<Mahjong.Domain.Rules.RoundSettlementCalculation?>? SettlementProvider { get; set; }

        internal TableProjectionContextData? RecoveredFacts { get; set; }

        internal Func<int, bool>? FuritenProvider { get; set; }

        internal Func<int, bool>? TemporaryFuritenProvider { get; set; }

        internal Func<int, bool>? RiichiFuritenProvider { get; set; }

        public LocalSnapshotFacts(
            LocalHostEnvironment environment,
            ITableClock clock,
            LocalTableHostOptions? options = null)
        {
            _environment = environment;
            _clock = clock;
            _initialCheatState = options == null ? InitialCheatState : CreateInitialCheatState(options);
        }

        public RoundStateMachine CreateInitialRound(LocalTableHostOptions options)
        {
            return CreateRound(
                options,
                options.RoomId + "-r1",
                0,
                1,
                0,
                0,
                new long[] { 25_000L, 25_000L, 25_000L, 25_000L },
                0);
        }

        internal ShuffleSeeThroughResolution ResolveOpening(LocalTableHostOptions options, string roundId, bool allowTargets)
        {
            var state = options.MatchCheatState ?? CreateInitialCheatState(options);
            var selections = new ShuffleSelection?[4];
            if (options.OpeningSelections != null)
                for (int i = 0; i < 4; i++) selections[i] = options.OpeningSelections[i];
            else if (options.OpeningShuffleTarget.HasValue)
                selections[0] = new ShuffleSelection(options.OpeningShuffleTarget.Value);
            var declarations = options.ConfirmedSeeThroughSeats?.Invoke(roundId) ?? Array.Empty<int>();
            foreach (int seat in declarations)
            {
                if ((uint)seat > 3) throw new LocalTableException(LocalTableErrorKind.InvalidOptions, "Invalid see-through seat.");
                selections[seat] = new ShuffleSelection(selections[seat]?.Target, seeThrough: true);
            }
            var ai = options.Ai;
            if (allowTargets && ai.AllowOpeningShuffle && ai.AllowCheats &&
                ai.ProfileId == LocalAiProfiles.RandomCheatBasic && ai.MaxSpendPerRound >= ShuffleSelection.TargetCost)
            {
                for (int seat = 0; seat < 4; seat++)
                {
                    if (options.SeatPlan.Contains(seat) || selections[seat] != null ||
                        state.Ledger.BalanceOf(seat) - ShuffleSelection.TargetCost < ai.ReservePoints) continue;
                    if (_environment.ResolveDouble() < GameRuleConfig.ProductAiOpeningProbability)
                        selections[seat] = new ShuffleSelection((ShuffleTarget)_environment.ResolveInt(6));
                }
            }
            var resolution = ShuffleSeeThroughResolver.Resolve(selections, seeThroughEnabled: true);
            options.MatchCheatState = resolution.SettleOpening(state, roundId);
            options.OpeningResolved = true;
            return resolution;
        }

        public RoundStateMachine CreateRound(
            LocalTableHostOptions options,
            string roundId,
            int dealerSeat,
            int roundWind,
            int roundNumber,
            int honba,
            IReadOnlyList<long> scores,
            int riichiSticks,
            bool automaticFourWinds = false,
            bool? automaticFourKans = null)
        {
            if (options == null)
            {
                throw new ArgumentNullException(nameof(options));
            }

            var order = new List<TileId>(TileId.Count);
            for (int i = 0; i < TileId.Count; i++)
            {
                order.Add(new TileId(i));
            }

            for (int i = order.Count - 1; i > 0; i--)
            {
                int j = _environment.ResolveInt(i + 1);
                TileId swap = order[i];
                order[i] = order[j];
                order[j] = swap;
            }

            RecordedRandomDraw wall = RecordedRandomDraw.Create(roundId + "-wall", order);
            var resolution = ResolveOpening(options, roundId, allowTargets: true);
            if (resolution.EffectiveCasterCount > 0)
            {
                ShuffleSynthesisResult shaped = ShuffleWallSynthesizer.ShapeAndRecord(
                    roundId + "-opening-shuffle", order, _environment.ResolveDouble, dealerSeat,
                    resolution.EffectivePlans, options.GameRules?.Shuffle ?? ShuffleConfig.ForBalancedRound(seeThroughEnabled: true));
                if (!shaped.IsSuccess || shaped.Wall == null)
                    throw new LocalTableException(LocalTableErrorKind.Unavailable,
                        "Opening shuffle failed: " + shaped.Error?.Code);
                wall = shaped.Wall;
            }
            TilePositionMap dealt = TilePositionMap.CreateDealt(wall, dealerSeat);
            var spec = new RoundSpec(
                roundId,
                dealerSeat,
                roundWind,
                roundNumber,
                honba,
                scores,
                riichiSticks,
                options.ConfirmSeatZeroDraw,
                automaticFourWinds || options.GameRules?.AutomaticFourWinds == true,
                automaticFourKans ?? options.GameRules?.AutomaticFourKans ?? (options.CheatLifecycleMode == CheatLifecycleMode.RuntimeArming));
            return RoundStateMachine.CreateDealt(spec, dealt, RoundPhase.CheatWindow);
        }

        public TableCheckpoint CreateInitialCheckpoint(LocalTableHostOptions options, RoundStateMachine round)
        {
            // Only the frozen C04 fixtures are composed from legally pre-advanced
            // Domain history before LocalHost owns a durable event stream. Keep all
            // ordinary LocalHost and existing test-fixture composition at version 0.
            if (round == null) throw new ArgumentNullException(nameof(round));
            ulong initialVersion = round.RoundId.StartsWith("c04-", StringComparison.Ordinal)
                ? checked((ulong)round.Version)
                : 0UL;
            var initialStateVersion = new StateVersion(initialVersion);
            var initialEventSeq = new EventSeq(0);
            var controllers = new Dictionary<int, SeatControllerKind>();
            for (int seat = 0; seat < 4; seat++)
                controllers[seat] = options.SeatPlan.Contains(seat)
                    ? SeatControllerKind.LocalHuman
                    : SeatControllerKind.Computer;
            var registry = new ControlRegistry(new DisconnectPolicy(), controllers);
            var clock = new DecisionClock(ConfigureDecisionClock(options.UseFourSecondTurns));
            clock.BeginRound(round.RoundId, 0L);
            ulong utc = NowUtc();
            string boot = _environment.ResolveId();
            TableTimingCheckpoint timing = TableCheckpointFactory.CaptureTiming(
                clock,
                Array.Empty<PendingDecision>(),
                0L,
                utc,
                boot);

            CheatState cheat = options.MatchCheatState ?? CreateInitialCheatState(options);
            TileMarkTransition registration = cheat.TileMarks.RegisterDealtRound(round.RoundId);
            if (!registration.Success)
            {
                throw new LocalTableException(
                    LocalTableErrorKind.Unavailable,
                    "The initial cheat state cannot register the round: " + registration.Error);
            }

            cheat = cheat.WithTileMarks(registration.State);
            TableProjectionContextData facts = Capture(new TableProjectionContextRequest(
                options.RoomId,
                round,
                initialStateVersion,
                initialEventSeq,
                new OwnerEpoch(1),
                0L,
                0L,
                0L,
                (long)utc,
                Array.Empty<TableEventRecord>()));
            byte[] factsPayload = TableProjectionFactsCodec.Encode(facts);

            return TableCheckpointFactory.Create(
                options.RoomId,
                round,
                initialStateVersion,
                initialEventSeq,
                new TableControlCheckpoint(registry.Capture(), 0L),
                timing,
                options.RulesetVersion,
                boot,
                utc,
                TableCheatLedgerCheckpoint.FromCheatState(cheat, options.GameRules?.IsProduct == true ? options.GameRules : null),
                factsPayload,
                1L,
                0L,
                Array.Empty<TableEventRecord>(),
                Array.Empty<TableCommandBinding>());
        }

        internal static DecisionClockConfig ConfigureDecisionClock(bool useFourSecondTurns) =>
            useFourSecondTurns
                ? new DecisionClockConfig(baseMillis: 4_000L, reserveMillis: 20_000L)
                : new DecisionClockConfig(baseMillis: 20_000L, reserveMillis: 3_000L);

        internal static CheatState CreateInitialCheatState(LocalTableHostOptions options)
        {
            if (options.MatchCheatState != null) return options.MatchCheatState;
            CheatState state = CheatState.Initialize(
                options.GameRules?.Economy ?? options.CheatEconomy,
                options.SeatCharacters?.ForSeat(0) ?? options.PlayerCharacterId,
                options.GameRules?.LifecycleMode ?? options.CheatLifecycleMode);
            string id = options.SeatCharacters?.ForSeat(0) ?? options.PlayerCharacterId;
            state = state.WithTileMarks(options.CarriedTileMarks ?? LocalTableHostOptions.CreateMarks(
                options.SeatCharacters?.SnailSeatMask ?? (options.SnailSeatMask | (id == PlayerCharacterIds.Snail ? 1 : 0)),
                options.SeatCharacters?.SkunkSeatMask ?? (options.SkunkSeatMask | (id == PlayerCharacterIds.Skunk ? 1 : 0)),
                options.SeatCharacters?.OwlSeatMask ?? (options.OwlSeatMask | (id == PlayerCharacterIds.Owl ? 1 : 0))));
            return options.SeatCharacters == null ? state : state.WithSeatCharacters(options.SeatCharacters);
        }

        public TableProjectionContextData Capture(TableProjectionContextRequest request)
        {
            if (request == null)
            {
                throw new ArgumentNullException(nameof(request));
            }

            RoundStateMachine round = request.Round;
            if (RecoveredFacts != null &&
                string.Equals(RecoveredFacts.RoundId, round.RoundId, StringComparison.Ordinal) &&
                RecoveredFacts.StateVersion == request.StateVersion)
            {
                // Older checkpoints can contain the committed Pon/Chi/Riichi journal
                // entries but predate their typed event facts. Rebuild only these newly
                // public facts from this exact round/history; keep previously persisted
                // tsumogiri, settlement and private facts intact.
                var recoveredEventFacts = new List<TableProjectionEventFact>();
                for (int i = 0; i < RecoveredFacts.EventFacts.Count; i++)
                {
                    TableProjectionEventFact fact = RecoveredFacts.EventFacts[i];
                    if (fact.Type != ProtocolEventType.PonDeclared &&
                        fact.Type != ProtocolEventType.ChiDeclared &&
                        fact.Type != ProtocolEventType.RiichiDeclared)
                    {
                        recoveredEventFacts.Add(fact);
                    }
                }

                IReadOnlyList<TableProjectionEventFact> rebuilt = BuildEventFacts(request);
                for (int i = 0; i < rebuilt.Count; i++)
                {
                    TableProjectionEventFact fact = rebuilt[i];
                    if (fact.Type == ProtocolEventType.PonDeclared ||
                        fact.Type == ProtocolEventType.ChiDeclared ||
                        fact.Type == ProtocolEventType.RiichiDeclared)
                    {
                        recoveredEventFacts.Add(fact);
                    }
                }

                return new TableProjectionContextData(
                    RecoveredFacts.RoundId,
                    RecoveredFacts.StateVersion,
                    RecoveredFacts.SessionVersion,
                    RecoveredFacts.Cheat,
                    RecoveredFacts.PublicFacts,
                    RecoveredFacts.PrivateFacts,
                    RecoveredFacts.Session,
                    RecoveredFacts.Policy,
                    recoveredEventFacts,
                    RecoveredFacts.ConcealedMeldFacts);
            }
            var publicFacts = new List<TableSeatPublicFacts>(4);
            var privateFacts = new List<TableSeatPrivateFacts>(4);
            var concealedMeldFacts = new List<TablePublicConcealedMeldFact>();
            int[] discardCounters = new int[4];
            var projectionEvents = new List<(RoundEventType Type, int Seat, TileId? Tile)>();
            if (round.RoundId.StartsWith("c04-", StringComparison.Ordinal))
            {
                // C04 is the sole opt-in path with a legally pre-advanced Domain round
                // before LocalHost has a durable event stream. Preserve its real public
                // river history without changing ordinary projection-source behavior.
                for (int i = 0; i < round.Events.Count; i++)
                {
                    RoundEvent record = round.Events[i];
                    projectionEvents.Add((record.Type, record.Seat, record.Tile));
                }
            }
            else
            {
                for (int i = 0; i < request.CommittedEvents.Count; i++)
                {
                    TableEventRecord record = request.CommittedEvents[i];
                    projectionEvents.Add((record.Type, record.Seat, record.Tile));
                }
            }

            for (int seat = 0; seat < 4; seat++)
            {
                var discards = new List<DiscardView>();
                TileId? seatDraw = null;
                bool riichiPending = false;
                for (int i = 0; i < projectionEvents.Count; i++)
                {
                    var record = projectionEvents[i];
                    if (record.Seat != seat)
                    {
                        continue;
                    }

                    if (record.Type == RoundEventType.RiichiDeclared)
                    {
                        riichiPending = true;
                        continue;
                    }

                    if (record.Type == RoundEventType.TileDrawn || record.Type == RoundEventType.RinshanDrawn)
                    {
                        seatDraw = record.Tile;
                        continue;
                    }

                    if (record.Type != RoundEventType.TileDiscarded || !record.Tile.HasValue)
                    {
                        continue;
                    }

                    TilePosition position = round.Tiles.PositionOf(record.Tile.Value);
                    if (position.Zone != TileZone.Discard || position.Seat != seat)
                    {
                        // A call keeps its original river Domain event, but the physical
                        // entity now belongs to the caller's meld rather than the river.
                        continue;
                    }

                    discardCounters[seat]++;
                    bool tsumogiri = seatDraw.HasValue && seatDraw.Value == record.Tile.Value;
                    discards.Add(new DiscardView(
                        unchecked((uint)record.Tile.Value.Value),
                        unchecked((uint)discardCounters[seat]),
                        riichiPending,
                        tsumogiri));
                    riichiPending = false;
                    seatDraw = null;
                }

                var melds = new List<TableMeldFact>();
                for (int i = 0; i < round.Melds.Count; i++)
                {
                    RoundMeld meld = round.Melds[i];
                    if (meld.Seat != seat)
                    {
                        continue;
                    }

                    var tiles = new List<uint>(meld.Tiles.Count);
                    for (int t = 0; t < meld.Tiles.Count; t++)
                    {
                        tiles.Add(unchecked((uint)meld.Tiles[t].Value));
                    }

                    if (meld.Kind == RoundMeldKind.ClosedKan)
                    {
                        // The public projection gets only an identity-free placeholder.
                        concealedMeldFacts.Add(new TablePublicConcealedMeldFact(seat));
                        melds.Add(new TableMeldFact(
                            ProtocolMeldType.ClosedKan,
                            tiles,
                            null,
                            ProtocolConstants.NoSeat));
                    }
                    else
                    {
                        melds.Add(new TableMeldFact(
                            MapMeld(meld.Kind),
                            tiles,
                            unchecked((uint)meld.CalledTile.Value),
                            meld.FromSeat));
                    }
                }

                publicFacts.Add(new TableSeatPublicFacts(seat, round.IsRiichi(seat), melds, discards));
                var history = new List<uint>(discards.Count);
                for (int i = 0; i < discards.Count; i++)
                {
                    history.Add(discards[i].TileId);
                }

                bool temporaryFuriten;
                bool riichiFuriten;
                if (request.Furiten != null &&
                    string.Equals(request.Furiten.RoundId, round.RoundId, StringComparison.Ordinal))
                {
                    temporaryFuriten = request.Furiten.IsTemporary(seat);
                    riichiFuriten = request.Furiten.IsRiichi(seat);
                }
                else
                {
                    temporaryFuriten = TemporaryFuritenProvider?.Invoke(seat) ?? false;
                    riichiFuriten = RiichiFuritenProvider?.Invoke(seat) ?? false;
                }

                bool furiten = temporaryFuriten || riichiFuriten;
                if (!furiten &&
                    TemporaryFuritenProvider == null &&
                    RiichiFuritenProvider == null &&
                    FuritenProvider != null)
                {
                    furiten = FuritenProvider(seat);
                }

                privateFacts.Add(new TableSeatPrivateFacts(
                    seat,
                    furiten,
                    false,
                    history,
                    temporaryFuriten,
                    riichiFuriten));
            }

            TableSessionProjection? session = null;
            if (round.IsFinished && round.GetResult() != null)
            {
                RoundResult result = round.GetResult()!;
                session = new TableSessionProjection(
                    false,
                    string.Empty,
                    result.FinalScores,
                    null,
                    result.RoundId);
            }

            return new TableProjectionContextData(
                round.RoundId,
                request.StateVersion,
                1UL,
                _initialCheatState,
                publicFacts,
                privateFacts,
                session,
                new TableProjectionPolicy(false, round.IsFinished, round.IsFinished),
                BuildEventFacts(request),
                concealedMeldFacts);
        }

        private IReadOnlyList<TableProjectionEventFact> BuildEventFacts(TableProjectionContextRequest request)
        {
            var facts = new List<TableProjectionEventFact>();
            RoundStateMachine round = request.Round;
            var wallBySeq = new Dictionary<ulong, uint>();
            long wall = round.Tiles.WallRemaining;
            for (int i = request.CommittedEvents.Count - 1; i >= 0; i--)
            {
                TableEventRecord record = request.CommittedEvents[i];
                if (record.Type == RoundEventType.RinshanDrawn)
                {
                    wall++;
                    continue;
                }

                if (record.Type == RoundEventType.TileDrawn)
                {
                    wallBySeq[record.Seq.Value] = unchecked((uint)Math.Max(0L, wall));
                    wall++;
                }
            }

            int discardOrdinal = 0;
            for (int i = 0; i < request.CommittedEvents.Count; i++)
            {
                TableEventRecord record = request.CommittedEvents[i];
                ProtocolEventType type;
                TableProjectionEventFacts? value = null;
                switch (record.Type)
                {
                    case RoundEventType.TilesDealt:
                    case RoundEventType.DoraRevealed:
                        type = record.Type == RoundEventType.TilesDealt
                            ? ProtocolEventType.DealingComplete
                            : ProtocolEventType.DoraRevealed;
                        value = new TableProjectionEventFacts(turnNumber: 1U);
                        break;
                    case RoundEventType.TileDrawn:
                        type = ProtocolEventType.TileDrawn;
                        value = new TableProjectionEventFacts(
                            turnNumber: unchecked((uint)(i + 1)),
                            wallRemaining: wallBySeq.TryGetValue(record.Seq.Value, out uint wallRemaining)
                                ? wallRemaining
                                : unchecked((uint)Math.Max(0L, round.Tiles.WallRemaining)));
                        break;
                    case RoundEventType.RinshanDrawn:
                        type = ProtocolEventType.RinshanDraw;
                        value = new TableProjectionEventFacts(turnNumber: unchecked((uint)(i + 1)));
                        break;
                    case RoundEventType.TileDiscarded:
                        discardOrdinal++;
                        type = ProtocolEventType.TileDiscarded;
                        value = new TableProjectionEventFacts(
                            turnNumber: unchecked((uint)discardOrdinal),
                            riichiDiscard: false,
                            tsumogiri: false,
                            discardTileId: record.Tile.HasValue
                                ? unchecked((uint)record.Tile.Value.Value)
                                : (uint?)null);
                        break;
                    case RoundEventType.KanDeclared:
                        type = ProtocolEventType.KanDeclared;
                        RoundMeld? kanMeld = null;
                        for (int m = round.Melds.Count - 1; m >= 0; m--)
                        {
                            RoundMeld candidate = round.Melds[m];
                            if (candidate.Seat == record.Seat &&
                                (candidate.Kind == RoundMeldKind.ClosedKan ||
                                 candidate.Kind == RoundMeldKind.OpenKan ||
                                 candidate.Kind == RoundMeldKind.AddedKan))
                            {
                                if (record.Tile.HasValue &&
                                    (candidate.CalledTile == record.Tile.Value || MeldContainsTile(candidate, record.Tile.Value)))
                                {
                                    kanMeld = candidate;
                                    break;
                                }
                            }
                        }

                        value = new TableProjectionEventFacts(
                            turnNumber: unchecked((uint)(i + 1)),
                            meld: kanMeld != null ? ToMeldView(kanMeld) : null,
                            fromSeat: kanMeld?.Kind == RoundMeldKind.ClosedKan ? ProtocolConstants.NoSeat : kanMeld?.FromSeat);
                        break;
                    case RoundEventType.ChiDeclared:
                    case RoundEventType.PonDeclared:
                        type = record.Type == RoundEventType.ChiDeclared
                            ? ProtocolEventType.ChiDeclared
                            : ProtocolEventType.PonDeclared;
                        MeldView callMeld = TableCommittedCallFacts.RequireCallMeld(round, record);
                        value = new TableProjectionEventFacts(
                            turnNumber: TableCommittedCallFacts.RequireTurnNumber(round, record),
                            meld: callMeld,
                            fromSeat: callMeld.FromSeat);
                        break;
                    case RoundEventType.RiichiDeclared:
                        if (!record.Tile.HasValue)
                            throw new InvalidOperationException("RiichiDeclared requires its committed discard tile.");
                        type = ProtocolEventType.RiichiDeclared;
                        value = new TableProjectionEventFacts(
                            turnNumber: TableCommittedCallFacts.RequireTurnNumber(round, record),
                            discardTileId: unchecked((uint)record.Tile.Value.Value),
                            doubleRiichi: TableCommittedCallFacts.RequireDoubleRiichi(round, record));
                        break;
                    case RoundEventType.TsumoWin:
                    case RoundEventType.RonWin:
                        type = record.Type == RoundEventType.TsumoWin
                            ? ProtocolEventType.TsumoWin
                            : ProtocolEventType.RonWin;
                        RoundResult? win = round.GetResult();
                        if (win == null)
                        {
                            continue;
                        }

                        Mahjong.Domain.Rules.RoundSettlementCalculation? calculation = SettlementProvider?.Invoke();
                        IReadOnlyList<YakuView>? yaku = null;
                        uint? han = null;
                        uint? fu = null;
                        long? score = null;
                        if (calculation != null &&
                            string.Equals(calculation.SourceRoundId, round.RoundId, StringComparison.Ordinal) &&
                            calculation.Breakdown != null)
                        {
                            var views = new List<YakuView>();
                            for (int y = 0; y < calculation.Breakdown.Yaku.Count; y++)
                            {
                                Mahjong.Domain.Rules.YakuHit hit = calculation.Breakdown.Yaku[y];
                                if (hit.Han > 0)
                                {
                                    views.Add(new YakuView(hit.Code, unchecked((uint)hit.Han)));
                                }
                            }

                            yaku = views;
                            han = unchecked((uint)calculation.Breakdown.TotalYakuHan);
                            fu = unchecked((uint)calculation.Breakdown.Fu.FinalFu);
                            score = calculation.Breakdown.TotalPoints;
                        }

                        value = new TableProjectionEventFacts(
                            turnNumber: unchecked((uint)(i + 1)),
                            loserSeat: win.Outcome.LoserSeat >= 0 ? win.Outcome.LoserSeat : (int?)null,
                            yaku: yaku,
                            han: han,
                            fu: fu,
                            score: score,
                            finalScores: Scores(win.FinalScores));
                        break;
                    case RoundEventType.ExhaustiveDraw:
                    case RoundEventType.AbortiveDraw:
                        type = ProtocolEventType.DrawGame;
                        RoundResult? draw = round.GetResult();
                        if (draw == null)
                        {
                            continue;
                        }

                        value = new TableProjectionEventFacts(
                            turnNumber: unchecked((uint)(i + 1)),
                            tenpaiPlayers: draw.Outcome.TenpaiSeats,
                            finalScores: Scores(draw.FinalScores));
                        break;
                    case RoundEventType.RoundEnded:
                        type = ProtocolEventType.RoundEnded;
                        value = new TableProjectionEventFacts(
                            turnNumber: unchecked((uint)(i + 1)),
                            roundWind: unchecked((uint)round.RoundWind),
                            roundNumber: unchecked((uint)round.RoundNumber));
                        break;
                    default:
                        continue;
                }

                if (value != null)
                {
                    facts.Add(new TableProjectionEventFact(
                        type,
                        record.Seq,
                        record.CommandVersion,
                        unchecked((uint)record.Ordinal),
                        value));
                }
            }

            return facts;
        }

        private static IReadOnlyList<ScoreView> Scores(IReadOnlyList<long> values)
        {
            var list = new List<ScoreView>(values.Count);
            for (int i = 0; i < values.Count; i++)
            {
                list.Add(new ScoreView(i, values[i]));
            }

            return list;
        }

        private static ProtocolMeldType MapMeld(RoundMeldKind kind)
        {
            switch (kind)
            {
                case RoundMeldKind.Chi: return ProtocolMeldType.Chi;
                case RoundMeldKind.Pon: return ProtocolMeldType.Pon;
                case RoundMeldKind.OpenKan: return ProtocolMeldType.OpenKan;
                case RoundMeldKind.AddedKan: return ProtocolMeldType.AddedKan;
                case RoundMeldKind.ClosedKan: return ProtocolMeldType.ClosedKan;
                default: throw new ArgumentOutOfRangeException(nameof(kind), kind, "Unknown meld kind.");
            }
        }

        private static MeldView ToPonMeldView(RoundMeld meld)
        {
            var tiles = new List<uint>(3);
            for (int t = 0; t < Math.Min(3, meld.Tiles.Count); t++)
            {
                tiles.Add(unchecked((uint)meld.Tiles[t].Value));
            }

            return new MeldView(
                ProtocolMeldType.Pon,
                tiles,
                unchecked((uint)meld.CalledTile.Value),
                meld.FromSeat);
        }

        private static MeldView ToMeldView(RoundMeld meld)
        {
            var tiles = new List<uint>(meld.Tiles.Count);
            for (int t = 0; t < meld.Tiles.Count; t++)
            {
                tiles.Add(unchecked((uint)meld.Tiles[t].Value));
            }

            if (meld.Kind == RoundMeldKind.ClosedKan)
            {
                return new MeldView(
                    ProtocolMeldType.ClosedKan,
                    tiles,
                    null,
                    ProtocolConstants.NoSeat);
            }

            return new MeldView(
                MapMeld(meld.Kind),
                tiles,
                unchecked((uint)meld.CalledTile.Value),
                meld.FromSeat);
        }

        private static bool MeldContainsTile(RoundMeld meld, TileId tile)
        {
            for (int i = 0; i < meld.Tiles.Count; i++)
            {
                if (meld.Tiles[i] == tile)
                {
                    return true;
                }
            }

            return false;
        }

        private ulong NowUtc()
        {
            long value = _clock.UtcNowMs;
            return value < 0 ? 0UL : (ulong)value;
        }
    }
}
