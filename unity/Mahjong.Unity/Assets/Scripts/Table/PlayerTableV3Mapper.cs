#nullable enable
using System;
using System.Collections.Generic;
using Mahjong.Unity.UI.Prototype;

namespace Mahjong.Unity.Table
{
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

        public static V3TableRenderState Map(PlayerTableViewState view, V3Appearance? baseAppearance = null)
        {
            return Map(view, baseAppearance, sortOwnHand: false, publicSeatSplitDrawOverrides: null);
        }

        public static V3TableRenderState Map(PlayerTableViewState view, V3Appearance? baseAppearance, bool sortOwnHand)
        {
            return Map(view, baseAppearance, sortOwnHand, publicSeatSplitDrawOverrides: null);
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
            IReadOnlyList<bool?>? publicSeatSplitDrawOverrides)
        {
            if (view == null) throw new ArgumentNullException(nameof(view));

            var state = new V3TableRenderState();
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
            state.HasBoardData = board.HasData;
            if (!board.HasData)
            {
                state.RoundName = "-";
                return state;
            }

            int ownSeat = ResolveOwnSeat(view);
            bool activeTurnAllowed = board.Phase != PlayerGamePhase.RoundEnd &&
                                     board.Phase != PlayerGamePhase.MatchEnd &&
                                     board.Phase != PlayerGamePhase.Unknown;

            state.RoundName = FormatRoundName(board.RoundWind, board.RoundNumber);
            state.Remaining = (int)board.WallRemaining;
            state.RiichiSticks = (int)board.RiichiSticks;
            state.Honba = (int)board.Honba;
            state.DealerSeat = MapAbsoluteSeatToRelative(ownSeat, board.DealerSeat);
            state.CurrentTurnSeat = activeTurnAllowed ? MapAbsoluteSeatToRelative(ownSeat, board.CurrentSeat) : -1;
            int indicatorLimit = Math.Min(board.DoraIndicators.Count, V3DoraRules.MaxDoraIndicators);
            for (int i = 0; i < indicatorLimit; i++)
            {
                int faceIndex = TileFaceMapper.ToV3FaceIndex(board.DoraIndicators[i]);
                if (faceIndex >= 0) state.DoraIndicators.Add(faceIndex);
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
                target.IsCurrentTurn = activeTurnAllowed && absSeat == board.CurrentSeat;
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

                    MapDiscards(seatState.Discards, target);
                    MapMelds(seatState.Melds, absSeat, target);
                }
            }

            if (view.Identity.IsPrivateAuthorized && view.Own != null)
            {
                var closedTiles = new List<uint>(view.Own.ClosedTiles.Count);
                BuildDisplayedClosedTiles(view.Own, sortOwnHand, closedTiles);
                for (int i = 0; i < closedTiles.Count; i++)
                {
                    int faceIndex = TileFaceMapper.ToV3FaceIndex(closedTiles[i]);
                    if (faceIndex >= 0) state.Hand.Add(faceIndex);
                }

                if (view.Own.DrawnTileId.HasValue)
                {
                    state.Drawn = TileFaceMapper.ToV3FaceIndex(view.Own.DrawnTileId.Value);
                }
            }

            return state;
        }

        private static void MapDiscards(IReadOnlyList<PlayerDiscardState> discards, V3PublicSeat target)
        {
            for (int i = 0; i < discards.Count; i++)
            {
                PlayerDiscardState discard = discards[i];
                int faceIndex = TileFaceMapper.ToV3FaceIndex(discard.TileId);
                if (faceIndex < 0) continue;
                target.River.Add(faceIndex);
                if (discard.RiichiDiscard && target.Marker == 0)
                {
                    target.Marker = target.River.Count;
                }
            }
        }

        private static void MapMelds(IReadOnlyList<PlayerMeldState> melds, int absSeat, V3PublicSeat target)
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
                        target.Groups.Add(new V3Group(new[] { -1, t1, t2, -1 }, -1, false));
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
                    values[calledIndex] = calledFace;
                    bool skippedCalled = false;
                    bool skippedAdded = false;
                    int write = 0;
                    int sourceLimit = added && addedTileId.HasValue && meld.TileIds.Count >= 4 ? 4 : tileCount;
                    for (int t = 0; t < sourceLimit && write < tileCount; t++)
                    {
                        if (write == calledIndex) write++;
                        if (write >= tileCount) break;
                        uint id = meld.TileIds[t];
                        if (!skippedCalled && meld.CalledTileId.HasValue && id == meld.CalledTileId.Value)
                        {
                            skippedCalled = true;
                            continue;
                        }
                        if (added && !skippedAdded && addedTileId.HasValue && id == addedTileId.Value)
                        {
                            skippedAdded = true;
                            continue;
                        }
                        values[write++] = TileFaceMapper.ToV3FaceIndex(id);
                    }
                }
                else
                {
                    for (int t = 0; t < tileCount; t++)
                    {
                        values[t] = TileFaceMapper.ToV3FaceIndex(meld.TileIds[t]);
                    }
                }

                bool stackAdded = added && addedValue >= 0;
                target.Groups.Add(new V3Group(values, calledIndex, stackAdded, stackAdded ? addedValue : -1));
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
            if (handCount <= 0 || handCount % 3 != 2) return false;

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

            // Without confirmed action history (e.g., cold recovery / single snapshot), never guess hidden state:
            // - A preceding discard still present on the board indicates a normal draw occurred after that discard.
            // - The dealer's initial 14-tile hand before any discard or meld has an active drawn/extra tile.
            // - After a chi/pon call removes LastDiscard (LastDiscard == null with existing melds), stay conservative (false).
            if (board.LastDiscard != null)
            {
                return true;
            }

            if (absSeat == board.DealerSeat && seatState.Melds.Count == 0 && AllSeatsHaveNoDiscardsOrMelds(view))
            {
                return true;
            }

            return false;
        }

        private static bool AllSeatsHaveNoDiscardsOrMelds(PlayerTableViewState view)
        {
            for (int i = 0; i < 4; i++)
            {
                PlayerSeatState? s = view.Seat(i);
                if (s == null || !s.HasPublicData) continue;
                if (s.Discards.Count > 0 || s.Melds.Count > 0) return false;
            }
            return true;
        }

        private static int ResolveRelativeMeldSource(int callerSeat, int fromSeat)
        {
            if (fromSeat < 0 || fromSeat > 3 || fromSeat == callerSeat) return -1;
            if (fromSeat == (callerSeat + 3) % 4) return 0; // Left (Kamicha)
            if (fromSeat == (callerSeat + 2) % 4) return 1; // Across (Toimen)
            if (fromSeat == (callerSeat + 1) % 4) return 2; // Right (Shimocha)
            return -1;
        }
    }
}
