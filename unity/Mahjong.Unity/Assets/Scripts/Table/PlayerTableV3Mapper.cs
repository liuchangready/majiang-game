#nullable enable
using System;
using System.Collections.Generic;
using System.Linq;
using Mahjong.Unity.UI.Prototype;
using Mahjong.Unity.UI.Session;

namespace Mahjong.Unity.Table
{
    /// <summary>Ephemeral presentation permission for one fresh authority and one binding.</summary>
    public sealed class V3OpeningGrant
    {
        public V3OpeningGrant(string matchId, string roundId, long generation, SessionBindingView binding, ulong controlEpoch, ulong version, ulong sequence, Func<bool>? valid = null)
        {
            MatchId = matchId; RoundId = roundId; Generation = generation;
            Binding = binding ?? throw new ArgumentNullException(nameof(binding));
            ControlEpoch = controlEpoch; Version = version; Sequence = sequence; _valid = valid;
        }
        public string MatchId { get; }
        public string RoundId { get; }
        public long Generation { get; }
        public SessionBindingView Binding { get; }
        public ulong ControlEpoch { get; }
        public ulong Version { get; }
        public ulong Sequence { get; }
        private readonly Func<bool>? _valid;
        public bool IsStillValid => _valid != null && _valid();

        public bool Allows(PlayerTableViewState view) => AllowsOpeningFacts(view, false);

        public bool AllowsOpeningFacts(PlayerTableViewState view, bool allowDecision)
        {
            var id = view.Identity; var own = view.Own; var board = view.Board;
            if (!IsStillValid || string.IsNullOrEmpty(MatchId) || string.IsNullOrEmpty(RoundId) || id.Generation != Generation ||
                id.Role != PlayerTableRole.Player || !id.IsPrivateAuthorized || id.Seat != Binding.SeatId || id.StateVersion != Version || id.EventSeq != Sequence ||
                id.SessionId != Binding.SessionId || id.RoomId != Binding.RoomId || id.ScopeId != Binding.ScopeId ||
                id.ConnectionEpoch != Binding.ConnectionEpoch || id.OwnerEpoch != Binding.OwnerEpoch ||
                id.BindingEpoch != Binding.BindingEpoch || id.RoundId != RoundId || own == null || own.RoundId != RoundId ||
                own.Control == null || own.Control.ControlledByComputer || own.Control.ControlEpoch != ControlEpoch || (!allowDecision && own.Decision != null) || view.Paused ||
                view.ConnectionState != Mahjong.Client.TableConnectionState.Ready || board.Paused || board.SessionFinished || own.DiscardHistory.Count != 0 ||
                !board.HasData || board.DealerSeat < 0 || board.DealerSeat > 3 || board.CurrentSeat != board.DealerSeat ||
                board.WallRemaining != 69 || board.DoraIndicators.Count != 1 || board.LastDiscard != null ||
                (board.Phase != PlayerGamePhase.Discard && board.Phase != PlayerGamePhase.CheatWindow) ||
                own.ClosedTiles.Count != 13 || own.DrawnTileId.HasValue != (id.Seat == board.DealerSeat)) return false;
            var tiles = new HashSet<uint>();
            foreach (uint tile in own.ClosedTiles) if (tile > 135 || !tiles.Add(tile)) return false;
            if (own.DrawnTileId.HasValue && !tiles.Add(own.DrawnTileId.Value)) return false;
            for (int seat = 0; seat < 4; seat++)
            {
                PlayerSeatState? state = view.Seat(seat);
                if (state == null || !state.HasPublicData || state.Riichi || state.HandCount != (uint)(seat == board.DealerSeat ? 14 : 13) ||
                    state.Discards.Count != 0 || state.Melds.Count != 0) return false;
            }
            return true;
        }
    }
    /// <summary>
    /// Converts an authoritative <see cref="PlayerTableViewState"/> projection into
    /// a <see cref="V3TableRenderState"/> in the Table assembly without creating any
    /// UI -> Table assembly dependency.
    /// </summary>
    public static class PlayerTableV3Mapper
    {
        private static readonly string[] RoundDigits = { "", "一", "二", "三", "四" };

        public static int ResolveOwnSeat(PlayerTableViewState view)
        {
            if (view == null) throw new ArgumentNullException(nameof(view));
            return view.Identity.Role == PlayerTableRole.Player &&
                   view.Identity.Seat >= 0 &&
                   view.Identity.Seat <= 3
                ? view.Identity.Seat
                : 0;
        }

        /// <summary>
        /// Maps screen-relative seat (0=Bottom/own, 1=Left/kamicha, 2=Top/toimen, 3=Right/shimocha)
        /// to absolute seat 0..3.
        /// </summary>
        public static int MapRelativeSeatToAbsolute(int ownSeat, int screenSeat)
        {
            return ((ownSeat % 4) + 4 - (screenSeat % 4)) % 4;
        }

        /// <summary>
        /// Maps absolute seat 0..3 to screen-relative seat (0=Bottom, 1=Left, 2=Top, 3=Right).
        /// </summary>
        public static int MapAbsoluteSeatToRelative(int ownSeat, int absoluteSeat)
        {
            if (absoluteSeat < 0 || absoluteSeat > 3) return -1;
            return ((ownSeat % 4) - absoluteSeat + 4) % 4;
        }

        /// <summary>
        /// Returns seat wind 0..3 (East, South, West, North) for <paramref name="absoluteSeat"/>
        /// given <paramref name="dealerSeat"/>, or -1 if invalid.
        /// </summary>
        public static int ComputeSeatWind(int absoluteSeat, int dealerSeat)
        {
            if (absoluteSeat < 0 || absoluteSeat > 3 || dealerSeat < 0 || dealerSeat > 3) return -1;
            return (absoluteSeat - dealerSeat + 4) % 4;
        }

        public static string FormatRoundName(uint roundWind, uint roundNumber)
        {
            int windIndex = (int)Math.Min(roundWind, 3u);
            char windChar = V3TableRenderState.Winds[windIndex];
            uint oneBasedRound = roundNumber + 1u;
            string roundPart = oneBasedRound <= 4u
                ? RoundDigits[oneBasedRound]
                : oneBasedRound.ToString(System.Globalization.CultureInfo.InvariantCulture);
            return $"{windChar}{roundPart}局";
        }

        // Local Lite's authority uses 1..4 for the round wind. The shared V3
        // mapper and seat winds retain their existing zero-based contract.
        public static string FormatLocalLiteRoundName(uint roundWind, uint roundNumber)
        {
            return roundWind is >= 1 and <= 4
                ? FormatRoundName(roundWind - 1, roundNumber)
                : string.Empty;
        }

        public static bool IsBeamCandidateSelectable(PlayerOwnState? own, PlayerBoardState board, PlayerBeamSwapCandidateState? candidate)
        {
            var wall = own?.LocalWallPositions;
            var offer = own?.Cheat?.BeamSwap;
            if (wall == null || offer == null || candidate == null ||
                !offer.Candidates.Any(item => BeamSwapPresentationPolicy.SameCandidate(item, candidate))) return false;
            uint index = candidate.SlotIndex;
            switch (candidate.SlotKind)
            {
                case PlayerBeamSwapSlotKind.Wall:
                    return index >= wall.Start && index < wall.EndExclusive && wall.OccupiedSlots.Contains(index);
                case PlayerBeamSwapSlotKind.DeadWall:
                    return index < 14 && (index >= 4 || index >= wall.RinshanPointer) &&
                        !(index >= 4 && index % 2 == 0 && (index - 4) / 2 < board.DoraIndicators.Count);
                case PlayerBeamSwapSlotKind.Replacement:
                    return index < 4 && index < wall.ReplacementCount;
                default:
                    return false;
            }
        }

        private static void MapWallPositions(PlayerOwnState own, PlayerBoardState board, V3TableRenderState state, bool showBeamCandidates)
        {
            PlayerLocalWallPositions wall = own.LocalWallPositions!;
            state.HasLocalWallPositions = true;
            state.WallStartSlot = (int)wall.Start;
            state.WallSpan = (int)(wall.EndExclusive - wall.Start);
            state.RinshanPointer = (int)wall.RinshanPointer;
            state.ReplacementCount = (int)wall.ReplacementCount;
            var occupied = new HashSet<uint>(wall.OccupiedSlots);
            var marks = new Dictionary<uint, uint>();
            var markedIds = new HashSet<uint>();
            PlayerTileMarkState? tileMark = own.Cheat?.TileMark;
            if (tileMark != null)
            {
                foreach (PlayerTileMarkGroupState group in tileMark.Groups)
                foreach (PlayerMarkedTileState tile in group.Tiles)
                {
                    markedIds.Add(tile.TileId);
                    if (string.Equals(tile.Area, "LOCAL_WALL", StringComparison.Ordinal) && occupied.Contains(tile.RiverPosition))
                        marks[tile.RiverPosition] = tile.TileId;
                }
            }
            PlayerBeamSwapState? beam = showBeamCandidates ? own.Cheat?.BeamSwap : null;
            state.WallOfferId = beam?.OfferId ?? string.Empty;
            for (uint slot = wall.Start; slot < wall.EndExclusive; slot++)
            {
                WallSlotLayout.TryGetAbsoluteCell((int)slot, (int)wall.Start, (int)wall.EndExclusive,
                    out int page, out int column, out int row);
                var projected = new V3WallSlot { Kind = 1, Index = (int)slot, Page = page, Column = column, Row = row,
                    Occupied = occupied.Contains(slot) };
                if (projected.Occupied && marks.TryGetValue(slot, out uint tileId))
                {
                    projected.Marked = true;
                    projected.MarkedTileId = tileId;
                    projected.Face = TileFaceMapper.ToV3FaceIndex(tileId);
                }
                if (beam != null && projected.Occupied)
                {
                    foreach (PlayerBeamSwapCandidateState candidate in beam.Candidates)
                    {
                          if (candidate.SlotKind != PlayerBeamSwapSlotKind.Wall || candidate.SlotIndex != slot || !IsBeamCandidateSelectable(own, board, candidate)) continue;
                        projected.Selectable = true;
                        projected.CandidateId = candidate.CandidateId;
                        projected.CandidateTileId = candidate.TileId;
                        if (candidate.TileId.HasValue && markedIds.Contains(candidate.TileId.Value))
                        { projected.Marked = true; projected.MarkedTileId = candidate.TileId.Value; }
                        if (candidate.TileId.HasValue)
                        {
                            projected.Face = TileFaceMapper.ToV3FaceIndex(candidate.TileId.Value);
                            projected.FaceIndependentlyVisible = own.Cheat?.LifecycleMode != PlayerCheatLifecycleMode.RuntimeArming;
                        }
                        break;
                    }
                }
                state.WallSlots.Add(projected);
            }
            for (int kind = 2; kind <= 3; kind++)
            {
                int count = kind == 2 ? 14 : 4;
                for (int index = 0; index < count; index++)
                {
                    bool occupiedSlot = kind == 2 ? index >= 4 || index >= wall.RinshanPointer : index < wall.ReplacementCount;
                    var projected = new V3WallSlot { Kind = kind, Index = index, Occupied = occupiedSlot };
                    if (kind == 2 && index >= 4 && index % 2 == 0)
                    {
                        int indicator = (index - 4) / 2;
                        if (indicator < board.DoraIndicators.Count)
                        {
                            projected.Face = TileFaceMapper.ToV3FaceIndex(board.DoraIndicators[indicator]);
                            projected.FaceIndependentlyVisible = true;
                        }
                    }
                    bool revealedIndicator = kind == 2 && index >= 4 && index % 2 == 0 &&
                                             (index - 4) / 2 < board.DoraIndicators.Count;
                    if (beam != null && occupiedSlot && !revealedIndicator)
                    {
                        foreach (PlayerBeamSwapCandidateState candidate in beam.Candidates)
                        {
                              if ((int)candidate.SlotKind != kind || candidate.SlotIndex != (uint)index || !IsBeamCandidateSelectable(own, board, candidate)) continue;
                            projected.Selectable = true;
                            projected.CandidateId = candidate.CandidateId;
                            projected.CandidateTileId = candidate.TileId;
                            if (candidate.TileId.HasValue && markedIds.Contains(candidate.TileId.Value))
                            { projected.Marked = true; projected.MarkedTileId = candidate.TileId.Value; }
                            if (candidate.TileId.HasValue)
                            {
                                projected.Face = TileFaceMapper.ToV3FaceIndex(candidate.TileId.Value);
                                projected.FaceIndependentlyVisible = own.Cheat?.LifecycleMode != PlayerCheatLifecycleMode.RuntimeArming;
                            }
                            break;
                        }
                    }
                    state.WallSlots.Add(projected);
                }
            }
        }

        public static V3TableRenderState Map(PlayerTableViewState view, V3Appearance? baseAppearance = null)
        {
            return Map(view, baseAppearance, sortOwnHand: false, publicSeatSplitDrawOverrides: null, opponentSlotTracker: null);
        }

        public static V3TableRenderState Map(PlayerTableViewState view, V3Appearance? baseAppearance, bool sortOwnHand)
        {
            return Map(view, baseAppearance, sortOwnHand, publicSeatSplitDrawOverrides: null, opponentSlotTracker: null);
        }

        public static V3TableRenderState Map(
            PlayerTableViewState view,
            V3Appearance? baseAppearance,
            bool sortOwnHand,
            IReadOnlyList<bool?>? publicSeatSplitDrawOverrides)
        {
            return Map(view, baseAppearance, sortOwnHand, publicSeatSplitDrawOverrides, opponentSlotTracker: null);
        }

        public static void BuildDisplayedClosedTiles(PlayerOwnState own, bool sortOwnHand, List<uint> output)
        {
            if (own == null) throw new ArgumentNullException(nameof(own));
            if (output == null) throw new ArgumentNullException(nameof(output));
            output.Clear();
            for (int i = 0; i < own.ClosedTiles.Count; i++)
            {
                output.Add(own.ClosedTiles[i]);
            }

            if (sortOwnHand)
            {
                output.Sort();
            }
        }

        /// <summary>
        /// Maps a confirmed view projection to V3 render state.
        /// <paramref name="publicSeatSplitDrawOverrides"/> supplies confirmed per-absolute-seat draw/meld
        /// action tracking (null = unknown, fall back conservatively to public board facts without guessing).
        /// </summary>
        public static V3TableRenderState Map(
            PlayerTableViewState view,
            V3Appearance? baseAppearance,
            bool sortOwnHand,
            IReadOnlyList<bool?>? publicSeatSplitDrawOverrides,
            V3OpponentMarkSlotTracker? opponentSlotTracker,
            bool showBeamCandidates = false,
            long nowMonotonicMilliseconds = long.MaxValue)
        {
            if (view == null) throw new ArgumentNullException(nameof(view));

            var state = new V3TableRenderState();
            state.WallAuthorityKey = BeamSwapPresentationPolicy.BindingKey(view);
            state.WallSnapshotKey = view.Identity.StateVersion + "/" + view.Identity.EventSeq + "/" +
                view.Identity.StreamVersion + "/" + view.Identity.ProjectionSeq;
            if (baseAppearance != null)
            {
                state.Skin = new V3Appearance
                {
                    face = baseAppearance.face,
                    edge = baseAppearance.edge,
                    back = baseAppearance.back,
                    meldDepth = baseAppearance.meldDepth,
                    riverDepth = baseAppearance.riverDepth,
                    offsets = (UnityEngine.Vector2[])baseAppearance.offsets.Clone(),
                    scales = (float[])baseAppearance.scales.Clone(),
                    facePalette = baseAppearance.facePalette,
                    edgePalette = baseAppearance.edgePalette,
                    backPalette = baseAppearance.backPalette
                };
            }

            PlayerBoardState board = view.Board;
            bool isPrivateAuthorized = view.Identity.IsPrivateAuthorized &&
                                       view.Identity.Role == PlayerTableRole.Player &&
                                       view.Identity.Seat >= 0 &&
                                       view.Identity.Seat <= 3 &&
                                       view.Own != null;
            int ownSeat = ResolveOwnSeat(view);
            state.IsPrivateAuthorized = isPrivateAuthorized;
            state.ViewerSeat = isPrivateAuthorized ? ownSeat : -1;
            state.HasBoardData = board.HasData;
            if (!board.HasData)
            {
                state.RoundName = "-";
                opponentSlotTracker?.Clear();
                return state;
            }

            bool activeTurnAllowed = board.Phase != PlayerGamePhase.RoundEnd &&
                                     board.Phase != PlayerGamePhase.MatchEnd &&
                                     board.Phase != PlayerGamePhase.Unknown;
            bool turnHighlightAllowed = activeTurnAllowed && board.Phase != PlayerGamePhase.ResponseWindow;

            state.RoundName = FormatRoundName(board.RoundWind, board.RoundNumber);
            state.Remaining = (int)board.WallRemaining;
            state.RiichiSticks = (int)board.RiichiSticks;
            state.Honba = (int)board.Honba;
            state.DealerSeat = MapAbsoluteSeatToRelative(ownSeat, board.DealerSeat);
            state.CurrentTurnSeat = turnHighlightAllowed ? MapAbsoluteSeatToRelative(ownSeat, board.CurrentSeat) : -1;
            // The live wall advances to the next player after a discard, absent a call.
            // A kan draws from the dead wall first, leaving the next live draw in that same order.
            int actor = MapAbsoluteSeatToRelative(ownSeat, board.CurrentSeat);
            if (board.Phase == PlayerGamePhase.Draw)
                state.WallNextDrawSeat = actor;
            else if (actor >= 0 && (board.Phase == PlayerGamePhase.Discard ||
                     board.Phase == PlayerGamePhase.CheatWindow || board.Phase == PlayerGamePhase.ResponseWindow ||
                     board.Phase == PlayerGamePhase.KanDraw || board.Phase == PlayerGamePhase.ChankanWindow))
                state.WallProjectedDrawSeat = (actor + 3) % 4;

            PlayerTileMarkState? tileMark = isPrivateAuthorized ? view.Own!.Cheat?.TileMark : null;
            if (tileMark != null)
                foreach (PlayerTileMarkGroupState group in tileMark.Groups)
                    foreach (PlayerMarkedTileState tile in group.Tiles)
                    {
                        state.AuthorizedMarkedIds.Add(tile.TileId);
                        state.MarkRounds[tile.TileId] = tile.FutureRoundsRemaining ?? group.FutureRoundsRemaining;
                    }
            V3MarkIndex markIndex = BuildMarkIndex(tileMark, ownSeat);
            if (isPrivateAuthorized && view.Own!.Control != null && !view.Own.Control.ControlledByComputer &&
                !view.Paused && activeTurnAllowed && view.Own.LocalWallPositions != null)
            {
                MapWallPositions(view.Own, board, state,
                    showBeamCandidates && BeamSwapPresentationPolicy.IsUsable(view, nowMonotonicMilliseconds, false, false));
            }

            V3OpponentMarkSlotTracker effectiveTracker = opponentSlotTracker ?? new V3OpponentMarkSlotTracker();
            effectiveTracker.BeginSnapshot(isPrivateAuthorized, ownSeat, view.Identity.RoundId);

            int indicatorLimit = Math.Min(board.DoraIndicators.Count, V3DoraRules.MaxDoraIndicators);
            for (int i = 0; i < indicatorLimit; i++)
            {
                uint tileId = board.DoraIndicators[i];
                int faceIndex = TileFaceMapper.ToV3FaceIndex(tileId);
                if (faceIndex >= 0)
                {
                    state.DoraIndicators.Add(faceIndex);
                    state.DoraIndicatorIds.Add(tileId);
                    state.DoraIndicatorsMarked.Add(markIndex.IsExposedIndicatorMarked(tileId));
                }
            }

            var scoreBySeat = new Dictionary<int, long>(4);
            for (int i = 0; i < board.Scores.Count; i++)
            {
                scoreBySeat[board.Scores[i].Seat] = board.Scores[i].Score;
            }

            for (int screenSeat = 0; screenSeat < 4; screenSeat++)
            {
                int absSeat = MapRelativeSeatToAbsolute(ownSeat, screenSeat);
                V3PublicSeat target = state.Public[screenSeat];
                target.Wind = ComputeSeatWind(absSeat, board.DealerSeat);
                target.IsDealer = absSeat == board.DealerSeat;
                target.IsCurrentTurn = turnHighlightAllowed && absSeat == board.CurrentSeat;
                if (scoreBySeat.TryGetValue(absSeat, out long score))
                {
                    // Board.Scores from the authoritative projection already includes any riichi deduction.
                    target.Score = score;
                    target.HasScore = true;
                }

                PlayerSeatState? seatState = view.Seat(absSeat);
                if (seatState != null && seatState.HasPublicData)
                {
                    target.Riichi = seatState.Riichi;
                    int handCount = seatState.HandCount.HasValue ? (int)seatState.HandCount.Value : 0;
                    target.Count = handCount;
                    target.SplitDraw = ResolvePublicSplitDraw(view, board, seatState, absSeat, ownSeat, handCount, activeTurnAllowed, publicSeatSplitDrawOverrides);

                    MapDiscards(seatState.Discards, absSeat, markIndex, target);
                    if (board.LastDiscard != null)
                    {
                        for (int i = 0; i < seatState.Discards.Count; i++)
                            if (seatState.Discards[i].TileId == board.LastDiscard.TileId)
                            { state.LatestDiscardSeat = screenSeat; state.LatestDiscardIndex = i; break; }
                    }
                    MapMelds(seatState.Melds, absSeat, markIndex, target);

                    if (screenSeat >= 1 && screenSeat <= 3)
                    {
                        IReadOnlyList<uint> knownIds = markIndex.GetOpponentHandTileIds(absSeat);
                        // The owner projection identifies the opponent and marked
                        // entities, but explicitly does not reveal hand order.
                        // Keep the authorized bubble without fabricating slots.
                        effectiveTracker.ClearSeat(screenSeat);
                        var seen = new HashSet<uint>();
                        foreach (uint id in knownIds)
                        {
                            int face = TileFaceMapper.ToV3FaceIndex(id);
                            if (face < 0 || !seen.Add(id)) continue;
                            target.KnownHandTileIds.Add(id);
                            target.KnownHandFaces.Add(face);
                        }
                    }
                }
                else if (screenSeat >= 1 && screenSeat <= 3)
                {
                    effectiveTracker.ClearSeat(screenSeat);
                }
            }

            if (isPrivateAuthorized && view.Own != null)
            {
                var closedTiles = new List<uint>(view.Own.ClosedTiles.Count);
                BuildDisplayedClosedTiles(view.Own, sortOwnHand, closedTiles);
                for (int i = 0; i < closedTiles.Count; i++)
                {
                    uint tileId = closedTiles[i];
                    int faceIndex = TileFaceMapper.ToV3FaceIndex(tileId);
                    if (faceIndex >= 0)
                    {
                        state.Hand.Add(faceIndex);
                        state.HandTileIds.Add(tileId);
                        state.HandMarked.Add(markIndex.IsOwnHandMarked(tileId));
                    }
                }

                if (view.Own.DrawnTileId.HasValue)
                {
                    uint drawnId = view.Own.DrawnTileId.Value;
                    state.Drawn = TileFaceMapper.ToV3FaceIndex(drawnId);
                    state.DrawnTileId = state.Drawn >= 0 ? drawnId : (uint?)null;
                    state.DrawnMarked = state.Drawn >= 0 && markIndex.IsOwnHandMarked(drawnId);
                }

                for (int i = 0; i < view.Own.SleeveTiles.Count; i++)
                {
                    uint sleeveId = view.Own.SleeveTiles[i];
                    int faceIndex = TileFaceMapper.ToV3FaceIndex(sleeveId);
                    if (faceIndex >= 0)
                    {
                        state.SleeveTiles.Add(faceIndex);
                        state.SleeveTileIds.Add(sleeveId);
                        state.SleeveTileMarked.Add(markIndex.IsOwnHandMarked(sleeveId));
                    }
                }
            }

            return state;
        }

        private static void MapDiscards(
            IReadOnlyList<PlayerDiscardState> discards,
            int absSeat,
            V3MarkIndex markIndex,
            V3PublicSeat target)
        {
            for (int i = 0; i < discards.Count; i++)
            {
                PlayerDiscardState discard = discards[i];
                int faceIndex = TileFaceMapper.ToV3FaceIndex(discard.TileId);
                if (faceIndex < 0) continue;
                target.River.Add(faceIndex);
                target.RiverTileIds.Add(discard.TileId);
                target.RiverMarked.Add(markIndex.IsDiscardMarked(discard.TileId, absSeat, (uint)i));
                if (discard.RiichiDiscard && target.Marker == 0)
                {
                    target.Marker = target.River.Count;
                }
            }
        }

        private static void MapMelds(
            IReadOnlyList<PlayerMeldState> melds,
            int absSeat,
            V3MarkIndex markIndex,
            V3PublicSeat target)
        {
            for (int i = 0; i < melds.Count; i++)
            {
                PlayerMeldState meld = melds[i];
                if (meld.IsPlaceholder)
                {
                    target.Groups.Add(new V3Group(new[] { -1, -1, -1, -1 }, -1, false));
                    continue;
                }

                if (meld.Kind == PlayerMeldKind.ClosedKan)
                {
                    if (meld.TileIds.Count >= 4)
                    {
                        int t1 = TileFaceMapper.ToV3FaceIndex(meld.TileIds[1]);
                        int t2 = TileFaceMapper.ToV3FaceIndex(meld.TileIds[2]);
                        var closedMarked = new[]
                        {
                            false,
                            t1 >= 0 && markIndex.IsExposedMeldMarked(meld.TileIds[1], absSeat),
                            t2 >= 0 && markIndex.IsExposedMeldMarked(meld.TileIds[2], absSeat),
                            false
                        };
                        target.Groups.Add(new V3Group(new[] { -1, t1, t2, -1 }, -1, false, -1, closedMarked, false,
                            new uint?[] { null, t1 >= 0 ? meld.TileIds[1] : (uint?)null, t2 >= 0 ? meld.TileIds[2] : (uint?)null, null }));
                    }
                    else
                    {
                        target.Groups.Add(new V3Group(new[] { -1, -1, -1, -1 }, -1, false));
                    }
                    continue;
                }

                int source = ResolveRelativeMeldSource(absSeat, meld.FromSeat);
                bool added = meld.Kind == PlayerMeldKind.AddedKan;
                int calledIndex = meld.Kind == PlayerMeldKind.OpenKan && source == 2 ? 3 : source;

                int tileCount = added && meld.TileIds.Count >= 4 ? 3 : meld.TileIds.Count;
                if (tileCount <= 0) continue;

                var values = new int[tileCount];
                var marked = new bool[tileCount];
                var tileIds = new uint?[tileCount];
                int calledFace = meld.CalledTileId.HasValue
                    ? TileFaceMapper.ToV3FaceIndex(meld.CalledTileId.Value)
                    : -1;
                uint? addedTileId = null;
                int addedValue = -1;
                if (added &&
                    meld.TileIds.Count >= 4 &&
                    meld.CalledTileId.HasValue &&
                    meld.TileIds[3] != meld.CalledTileId.Value)
                {
                    // Authority Domain MeldsWithAddedKan appends the 4th tile at index 3.
                    // Never invent an added tile when the called identity is absent or contradicts index 3.
                    addedTileId = meld.TileIds[3];
                    addedValue = TileFaceMapper.ToV3FaceIndex(addedTileId.Value);
                }

                if (calledFace >= 0 && calledIndex >= 0 && calledIndex < tileCount)
                {
                    uint calledId = meld.CalledTileId!.Value;
                    values[calledIndex] = calledFace;
                    tileIds[calledIndex] = calledId;
                    marked[calledIndex] = markIndex.IsExposedMeldMarked(calledId, absSeat);
                    bool skippedCalled = false;
                    bool skippedAdded = false;
                    int write = 0;
                    int sourceLimit = added && addedTileId.HasValue && meld.TileIds.Count >= 4 ? 4 : tileCount;
                    for (int t = 0; t < sourceLimit && write < tileCount; t++)
                    {
                        if (write == calledIndex) write++;
                        if (write >= tileCount) break;
                        uint id = meld.TileIds[t];
                        if (!skippedCalled && id == calledId)
                        {
                            skippedCalled = true;
                            continue;
                        }
                        if (added && !skippedAdded && addedTileId.HasValue && id == addedTileId.Value)
                        {
                            skippedAdded = true;
                            continue;
                        }
                        int face = TileFaceMapper.ToV3FaceIndex(id);
                        values[write] = face;
                        if (face >= 0) tileIds[write] = id;
                        marked[write] = face >= 0 && markIndex.IsExposedMeldMarked(id, absSeat);
                        write++;
                    }
                }
                else
                {
                    for (int t = 0; t < tileCount; t++)
                    {
                        uint id = meld.TileIds[t];
                        int face = TileFaceMapper.ToV3FaceIndex(id);
                        values[t] = face;
                        if (face >= 0) tileIds[t] = id;
                        marked[t] = face >= 0 && markIndex.IsExposedMeldMarked(id, absSeat);
                    }
                }

                bool stackAdded = added && addedValue >= 0;
                bool addedMarked = stackAdded && addedTileId.HasValue && markIndex.IsExposedMeldMarked(addedTileId.Value, absSeat);
                target.Groups.Add(new V3Group(values, calledIndex, stackAdded, stackAdded ? addedValue : -1, marked, addedMarked,
                    tileIds, stackAdded ? addedTileId : null));
            }
        }

        private static bool ResolvePublicSplitDraw(
            PlayerTableViewState view,
            PlayerBoardState board,
            PlayerSeatState seatState,
            int absSeat,
            int ownSeat,
            int handCount,
            bool activeTurnAllowed,
            IReadOnlyList<bool?>? publicSeatSplitDrawOverrides)
        {
            if (handCount <= 0) return false;

            if (absSeat == ownSeat && view.Identity.IsPrivateAuthorized && view.Own != null)
            {
                return view.Own.DrawnTileId.HasValue;
            }

            if (!activeTurnAllowed || board.CurrentSeat != absSeat)
            {
                return false;
            }

            if (board.Phase != PlayerGamePhase.Discard && board.Phase != PlayerGamePhase.CheatWindow)
            {
                return false;
            }

            if (publicSeatSplitDrawOverrides != null &&
                absSeat >= 0 &&
                absSeat < publicSeatSplitDrawOverrides.Count &&
                publicSeatSplitDrawOverrides[absSeat].HasValue)
            {
                return publicSeatSplitDrawOverrides[absSeat]!.Value;
            }

            // A retained discard and the number of concealed tiles do not prove
            // a draw: the current player may have just called. A cold baseline
            // without an authorized draw fact therefore remains contiguous.
            return false;
        }

        private static int ResolveRelativeMeldSource(int callerSeat, int fromSeat)
        {
            if (fromSeat < 0 || fromSeat > 3 || fromSeat == callerSeat) return -1;
            if (fromSeat == (callerSeat + 3) % 4) return 0; // Left (Kamicha)
            if (fromSeat == (callerSeat + 2) % 4) return 1; // Across (Toimen)
            if (fromSeat == (callerSeat + 1) % 4) return 2; // Right (Shimocha)
            return -1;
        }

        private static V3MarkIndex BuildMarkIndex(PlayerTileMarkState? tileMark, int ownSeat)
        {
            var index = new V3MarkIndex();
            if (tileMark == null || tileMark.Groups.Count == 0)
            {
                return index;
            }

            for (int g = 0; g < tileMark.Groups.Count; g++)
            {
                PlayerTileMarkGroupState group = tileMark.Groups[g];
                if (group == null || group.Tiles.Count == 0) continue;

                for (int t = 0; t < group.Tiles.Count; t++)
                {
                    PlayerMarkedTileState tile = group.Tiles[t];
                    if (tile == null) continue;
                    string area = tile.Area ?? string.Empty;

                    if (string.Equals(area, "NOT_VISIBLE", StringComparison.Ordinal))
                    {
                        continue;
                    }

                    if (area.Length == 0)
                    {
                        // P3.2a unannotated entity-only fallback: allow matching only already-visible/own containers.
                        index.UnannotatedVisibleIds.Add(tile.TileId);
                        continue;
                    }

                    if (string.Equals(area, "OWN_HAND", StringComparison.Ordinal))
                    {
                        index.OwnHandIds.Add(tile.TileId);
                    }
                    else if (string.Equals(area, "OPPONENT_HAND", StringComparison.Ordinal))
                    {
                        if (tile.Seat >= 0 && tile.Seat <= 3 && tile.Seat != ownSeat)
                        {
                            index.AddOpponentHand(tile.Seat, tile.TileId);
                        }
                    }
                    else if (string.Equals(area, "DISCARD", StringComparison.Ordinal))
                    {
                        if (tile.Seat >= 0 && tile.Seat <= 3)
                        {
                            index.DiscardKeys.Add(new DiscardMarkKey(tile.TileId, tile.Seat, tile.RiverPosition));
                        }
                    }
                    else if (string.Equals(area, "EXPOSED_MELD", StringComparison.Ordinal))
                    {
                        index.ExposedMeldKeys.Add(new MeldMarkKey(tile.TileId, tile.Seat));
                    }
                    else if (string.Equals(area, "EXPOSED_INDICATOR", StringComparison.Ordinal))
                    {
                        index.ExposedIndicatorIds.Add(tile.TileId);
                    }
                }
            }

            return index;
        }

        private readonly struct DiscardMarkKey : IEquatable<DiscardMarkKey>
        {
            public readonly uint TileId;
            public readonly int Seat;
            public readonly uint RiverPosition;

            public DiscardMarkKey(uint tileId, int seat, uint riverPosition)
            {
                TileId = tileId;
                Seat = seat;
                RiverPosition = riverPosition;
            }

            public bool Equals(DiscardMarkKey other) =>
                TileId == other.TileId && Seat == other.Seat && RiverPosition == other.RiverPosition;

            public override bool Equals(object? obj) => obj is DiscardMarkKey other && Equals(other);

            public override int GetHashCode()
            {
                unchecked
                {
                    int hash = (int)TileId;
                    hash = (hash * 397) ^ Seat;
                    hash = (hash * 397) ^ (int)RiverPosition;
                    return hash;
                }
            }
        }

        private readonly struct MeldMarkKey : IEquatable<MeldMarkKey>
        {
            public readonly uint TileId;
            public readonly int Seat;

            public MeldMarkKey(uint tileId, int seat)
            {
                TileId = tileId;
                Seat = seat;
            }

            public bool Equals(MeldMarkKey other) => TileId == other.TileId && Seat == other.Seat;
            public override bool Equals(object? obj) => obj is MeldMarkKey other && Equals(other);

            public override int GetHashCode()
            {
                unchecked { return ((int)TileId * 397) ^ Seat; }
            }
        }

        private sealed class V3MarkIndex
        {
            private static readonly uint[] EmptyUints = Array.Empty<uint>();
            public readonly HashSet<uint> UnannotatedVisibleIds = new HashSet<uint>();
            public readonly HashSet<uint> OwnHandIds = new HashSet<uint>();
            public readonly HashSet<DiscardMarkKey> DiscardKeys = new HashSet<DiscardMarkKey>();
            public readonly HashSet<MeldMarkKey> ExposedMeldKeys = new HashSet<MeldMarkKey>();
            public readonly HashSet<uint> ExposedIndicatorIds = new HashSet<uint>();
            private readonly List<uint>?[] _opponentHandBySeat = new List<uint>?[4];

            public void AddOpponentHand(int absSeat, uint tileId)
            {
                List<uint>? list = _opponentHandBySeat[absSeat];
                if (list == null)
                {
                    list = new List<uint>();
                    _opponentHandBySeat[absSeat] = list;
                }

                if (!list.Contains(tileId))
                {
                    list.Add(tileId);
                }
            }

            public IReadOnlyList<uint> GetOpponentHandTileIds(int absSeat)
            {
                if (absSeat < 0 || absSeat > 3) return EmptyUints;
                return (IReadOnlyList<uint>?)_opponentHandBySeat[absSeat] ?? EmptyUints;
            }

            public bool IsOwnHandMarked(uint tileId) =>
                OwnHandIds.Contains(tileId) || UnannotatedVisibleIds.Contains(tileId);

            public bool IsDiscardMarked(uint tileId, int absSeat, uint riverPosition) =>
                DiscardKeys.Contains(new DiscardMarkKey(tileId, absSeat, riverPosition)) ||
                UnannotatedVisibleIds.Contains(tileId);

            public bool IsExposedMeldMarked(uint tileId, int absSeat) =>
                ExposedMeldKeys.Contains(new MeldMarkKey(tileId, absSeat)) ||
                ExposedMeldKeys.Contains(new MeldMarkKey(tileId, -1)) ||
                UnannotatedVisibleIds.Contains(tileId);

            public bool IsExposedIndicatorMarked(uint tileId) =>
                ExposedIndicatorIds.Contains(tileId) || UnannotatedVisibleIds.Contains(tileId);
        }
    }

    /// <summary>
    /// Maintains deterministic, collision-free, non-jumping display slot indices inside opponent backs
    /// for authorized <c>OPPONENT_HAND</c> marked tile entity IDs without implying true hidden sort order or draw slot.
    /// </summary>
    public sealed class V3OpponentMarkSlotTracker
    {
        private readonly Dictionary<uint, int>[] _slotsByScreenSeat =
        {
            new Dictionary<uint, int>(),
            new Dictionary<uint, int>(),
            new Dictionary<uint, int>(),
            new Dictionary<uint, int>()
        };

        private bool _hasContext;
        private int _viewerSeat = -1;
        private string _roundId = string.Empty;

        public void BeginSnapshot(bool isPrivateAuthorized, int viewerSeat, string? roundId)
        {
            if (!isPrivateAuthorized || viewerSeat < 0 || viewerSeat > 3)
            {
                Clear();
                return;
            }

            string normalizedRound = roundId ?? string.Empty;
            if (_hasContext &&
                (_viewerSeat != viewerSeat || !string.Equals(_roundId, normalizedRound, StringComparison.Ordinal)))
            {
                Clear();
            }

            _hasContext = true;
            _viewerSeat = viewerSeat;
            _roundId = normalizedRound;
        }

        public void Clear()
        {
            _hasContext = false;
            _viewerSeat = -1;
            _roundId = string.Empty;
            for (int i = 0; i < _slotsByScreenSeat.Length; i++)
            {
                _slotsByScreenSeat[i].Clear();
            }
        }

        public void ClearSeat(int screenSeat)
        {
            if (screenSeat >= 0 && screenSeat < _slotsByScreenSeat.Length)
            {
                _slotsByScreenSeat[screenSeat].Clear();
            }
        }

        public void AssignSlots(
            int screenSeat,
            int handCount,
            bool splitDraw,
            IReadOnlyList<uint>? knownEntityIds,
            List<int> slotFacesOut,
            List<uint> knownIdsOut,
            List<int>? knownFacesOut = null)
        {
            slotFacesOut.Clear();
            knownIdsOut.Clear();
            knownFacesOut?.Clear();

            if (screenSeat < 1 || screenSeat > 3)
            {
                return;
            }

            int count = Math.Clamp(handCount, 0, 14);
            Dictionary<uint, int> seatMap = _slotsByScreenSeat[screenSeat];
            if (count <= 0 || knownEntityIds == null || knownEntityIds.Count == 0)
            {
                seatMap.Clear();
                return;
            }

            var deduplicated = new List<uint>(knownEntityIds.Count);
            var activeSet = new HashSet<uint>();
            for (int i = 0; i < knownEntityIds.Count; i++)
            {
                uint id = knownEntityIds[i];
                if (TileFaceMapper.ToV3FaceIndex(id) < 0) continue;
                if (activeSet.Add(id))
                {
                    deduplicated.Add(id);
                }
            }

            if (deduplicated.Count == 0)
            {
                seatMap.Clear();
                return;
            }

            knownIdsOut.AddRange(deduplicated);
            if (knownFacesOut != null)
            {
                for (int i = 0; i < deduplicated.Count; i++)
                {
                    knownFacesOut.Add(TileFaceMapper.ToV3FaceIndex(deduplicated[i]));
                }
            }

            var staleKeys = new List<uint>();
            foreach (uint key in seatMap.Keys)
            {
                if (!activeSet.Contains(key))
                {
                    staleKeys.Add(key);
                }
            }
            for (int i = 0; i < staleKeys.Count; i++)
            {
                seatMap.Remove(staleKeys[i]);
            }

            int preferredRange = (splitDraw && count > 1) ? count - 1 : count;
            var used = new bool[count];
            var invalidExisting = new List<uint>();
            foreach (KeyValuePair<uint, int> kvp in seatMap)
            {
                int slot = kvp.Value;
                bool avoidSplitDrawTail = splitDraw && count > 1 && slot == count - 1 && deduplicated.Count <= preferredRange;
                if (slot < 0 || slot >= count || avoidSplitDrawTail || used[slot])
                {
                    invalidExisting.Add(kvp.Key);
                }
                else
                {
                    used[slot] = true;
                }
            }
            for (int i = 0; i < invalidExisting.Count; i++)
            {
                seatMap.Remove(invalidExisting[i]);
            }

            var unassigned = new List<uint>();
            for (int i = 0; i < deduplicated.Count; i++)
            {
                uint id = deduplicated[i];
                if (!seatMap.ContainsKey(id))
                {
                    unassigned.Add(id);
                }
            }

            unassigned.Sort();
            for (int i = 0; i < unassigned.Count; i++)
            {
                uint id = unassigned[i];
                int slot = FindFreeSlot(id, screenSeat, count, preferredRange, used);
                if (slot >= 0)
                {
                    seatMap[id] = slot;
                    used[slot] = true;
                }
            }

            for (int i = 0; i < count; i++)
            {
                slotFacesOut.Add(-1);
            }

            foreach (KeyValuePair<uint, int> kvp in seatMap)
            {
                if (kvp.Value >= 0 && kvp.Value < count)
                {
                    slotFacesOut[kvp.Value] = TileFaceMapper.ToV3FaceIndex(kvp.Key);
                }
            }
        }

        private static int FindFreeSlot(uint tileId, int screenSeat, int count, int preferredRange, bool[] used)
        {
            if (preferredRange > 0)
            {
                int start = (int)((tileId * 7u + (uint)screenSeat * 3u + 1u) % (uint)preferredRange);
                for (int offset = 0; offset < preferredRange; offset++)
                {
                    int candidate = (start + offset) % preferredRange;
                    if (!used[candidate])
                    {
                        return candidate;
                    }
                }
            }

            for (int candidate = preferredRange; candidate < count; candidate++)
            {
                if (!used[candidate])
                {
                    return candidate;
                }
            }

            return -1;
        }
    }
}
