using System;
using System.Collections.Generic;
using System.Runtime.CompilerServices;
using Mahjong.Domain;
using Mahjong.Domain.Cheat;
using Mahjong.Domain.Rules;

namespace Mahjong.Ai
{
    /// <summary>
    /// Production zero-allocation feature encoder for the frozen <c>ai-tensor-contract-v1</c>
    /// specification (<see cref="SchemaVersion"/>, layout v1, feature v1, capability contract v1).
    /// Encodes directly from an authoritatively captured <see cref="AiObservation"/> or
    /// <see cref="AiCheatOpportunity"/> plus its accompanying read-only table context into
    /// caller-preallocated <see cref="Span{T}"/> buffers.
    /// </summary>
    public static class AiFeatureEncoder
    {
        public const string SchemaVersion = "ai-tensor-contract-v1";
        public const int LayoutVersion = 1;
        public const int FeatureVersion = 1;
        public const int CapabilityContractVersion = 1;
        public const int SupportedCharacterTraitsVersion = 1;

        public const int BoardChannels = 76;
        public const int TileTypes = 34;
        public const int BoardLength = BoardChannels * TileTypes; // 2584

        public const int OrdinaryMaxActions = 48;
        public const int OrdinaryFeatureDim = 24;
        public const int LegalActionFeaturesLength = OrdinaryMaxActions * OrdinaryFeatureDim; // 1152
        public const int LegalActionMaskLength = OrdinaryMaxActions; // 48

        public const int CheatContextDim = 20;
        public const int StyleDim = 5;

        public const int CheatTotalSlots = 65;
        public const int CheatMaxRealOptions = 64;
        public const int CheatFeatureDim = 28;
        public const int CheatOptionFeaturesLength = CheatTotalSlots * CheatFeatureDim; // 1820
        public const int CheatOptionMaskLength = CheatTotalSlots; // 65

        public const int TotalSingleInputFloats =
            BoardLength +
            LegalActionFeaturesLength +
            LegalActionMaskLength +
            CheatContextDim +
            StyleDim +
            CheatOptionFeaturesLength +
            CheatOptionMaskLength; // 5694

        public const int TotalSingleOutputFloats = OrdinaryMaxActions + CheatTotalSlots + 1; // 114

        private const string CapabilityNone = "none";
        private const string CapabilityTileMark = "tile_mark";
        private const string CapabilitySleeveBloom = "sleeve_bloom";
        private const string CapabilityBeamSwap = "beam_swap";
        private const string OptionSleeveFirst = "sleeve-first";
        private const string OptionSleeveThird = "sleeve-third";
        private const string OptionBeamKeep = "beam-keep";

        private static readonly AiVisibleMeld[] EmptyMelds = Array.Empty<AiVisibleMeld>();
        private static readonly AiCheatPolicy DefaultDisabledCheatPolicy = new AiCheatPolicy(enabled: false);

        /// <summary>
        /// Encodes an ordinary decision window from <paramref name="observation"/> into
        /// <paramref name="output"/> without managed heap allocations.
        /// </summary>
        public static AiFeatureEncodingResult EncodeOrdinary(
            AiObservation observation,
            AiEncodedInputSpans output,
            AiEncodingTableContext? encodingContext = null,
            CharacterStyle? style = null,
            AiTensorContractVersion? expectedVersion = null)
        {
            if (observation == null)
            {
                throw new ArgumentNullException(nameof(observation));
            }

            output.Clear();

            if (!CheckVersionCompatibility(expectedVersion, out string versionReason))
            {
                return AiFeatureEncodingResult.Fallback(
                    AiEncodingWindowKind.Ordinary,
                    AiEncodingFallbackKind.OrdinaryWholeWindowHeuristic,
                    versionReason);
            }

            BasicAiContext? basic = observation.BasicContext;
            if (basic == null)
            {
                return AiFeatureEncodingResult.Fallback(
                    AiEncodingWindowKind.Ordinary,
                    AiEncodingFallbackKind.OrdinaryWholeWindowHeuristic,
                    "MISSING_BASIC_CONTEXT");
            }

            if (encodingContext != null &&
                encodingContext.DiscardTsumogiriFlags.Count != 0 &&
                encodingContext.DiscardTsumogiriFlags.Count != observation.VisibleDiscards.Count)
            {
                return AiFeatureEncodingResult.Fallback(
                    AiEncodingWindowKind.Ordinary,
                    AiEncodingFallbackKind.OrdinaryWholeWindowHeuristic,
                    "INVALID_ENCODING_CONTEXT");
            }

            EncodeStyle(output.CharacterStyle, style);

            Span<TileId> handBuffer = stackalloc TileId[14];
            Span<int> doraHits = stackalloc int[TileTypes];
            EncodeBoard(
                output.BoardFeatures,
                viewerSeat: observation.Seat,
                dealerSeat: observation.DealerSeat,
                roundWind: observation.RoundWind,
                roundNumber: observation.RoundNumber,
                honbaSticks: observation.HonbaSticks,
                riichiSticks: observation.RiichiSticks,
                remainingWallCount: observation.RemainingWallCount,
                phase: observation.Phase,
                scores: observation.Scores,
                myHandTileIds: observation.MyHandTileIds,
                myDrawnTileId: observation.MyDrawnTileId,
                ownMelds: observation.MyMelds,
                visibleMelds: observation.VisibleMelds,
                visibleDiscards: observation.VisibleDiscards,
                discardTsumogiriFlags: encodingContext?.DiscardTsumogiriFlags,
                visibleDoraIndicators: observation.VisibleDoraIndicators,
                lastDiscard: basic.LastDiscard,
                seatRiichi: encodingContext?.SeatRiichi,
                selfRiichi: basic.IsRiichi,
                concealedKanCounts: encodingContext?.ConcealedKanCounts,
                selfFuriten: encodingContext != null && encodingContext.SelfFuriten,
                activeTileMarkGroups: encodingContext?.ActiveTileMarkGroups,
                cheatOpportunity: null,
                handBuffer: handBuffer,
                out _,
                doraHits: doraHits,
                out _);

            IReadOnlyList<LegalActionOption> legalActions = observation.LegalActions;
            if (legalActions.Count == 0 || legalActions.Count > OrdinaryMaxActions)
            {
                return AiFeatureEncodingResult.Fallback(
                    AiEncodingWindowKind.Ordinary,
                    AiEncodingFallbackKind.OrdinaryWholeWindowHeuristic,
                    "ORDINARY_CAPACITY_OVERFLOW");
            }

            if (!TryEncodeLegalActions(
                    output.LegalActionFeatures,
                    output.LegalActionMask,
                    legalActions,
                    basic,
                    observation.MyDrawnTileId,
                    doraHits,
                    out string actionError))
            {
                // Fail closed: never expose a half-written ordinary buffer as valid.
                output.Clear();
                return AiFeatureEncodingResult.Fallback(
                    AiEncodingWindowKind.Ordinary,
                    AiEncodingFallbackKind.OrdinaryWholeWindowHeuristic,
                    actionError);
            }

            return AiFeatureEncodingResult.Success(AiEncodingWindowKind.Ordinary, legalActions.Count);
        }

        /// <summary>
        /// Encodes a cheat activation or paid-offer window from <paramref name="opportunity"/>
        /// and <paramref name="visibleContext"/> into <paramref name="output"/> without managed
        /// heap allocations (using <c>spentThisRound = 0</c>).
        /// </summary>
        public static AiFeatureEncodingResult EncodeCheat(
            AiCheatOpportunity opportunity,
            ScoredCheatVisibleContext? visibleContext,
            AiEncodedInputSpans output,
            AiEncodingTableContext? encodingContext = null,
            AiCheatPolicy? policy = null,
            CharacterStyle? style = null,
            AiTensorContractVersion? expectedVersion = null)
        {
            return EncodeCheat(
                opportunity,
                visibleContext,
                spentThisRound: 0,
                output,
                encodingContext,
                policy,
                style,
                expectedVersion);
        }

        /// <summary>
        /// Encodes a cheat window with an explicit <paramref name="spentThisRound"/> captured
        /// from the same authoritative snapshot (for example <c>TableAiCheatOpportunity.SpentThisRound</c>).
        /// </summary>
        public static AiFeatureEncodingResult EncodeCheat(
            AiCheatOpportunity opportunity,
            ScoredCheatVisibleContext? visibleContext,
            int spentThisRound,
            AiEncodedInputSpans output,
            AiEncodingTableContext? encodingContext = null,
            AiCheatPolicy? policy = null,
            CharacterStyle? style = null,
            AiTensorContractVersion? expectedVersion = null)
        {
            if (opportunity == null)
            {
                throw new ArgumentNullException(nameof(opportunity));
            }

            output.Clear();

            AiEncodingWindowKind windowKind = opportunity.IsOfferChoice
                ? AiEncodingWindowKind.CheatPaidOffer
                : AiEncodingWindowKind.CheatOptionalActivation;
            AiEncodingFallbackKind fallbackKind = opportunity.IsOfferChoice
                ? AiEncodingFallbackKind.CheatPaidOfferSafeDefault
                : AiEncodingFallbackKind.CheatOptionalSlot0Skip;
            string? safeDefaultOptionId = opportunity.IsOfferChoice
                ? FindSafeDefaultOptionId(opportunity.Options)
                : null;

            if (!CheckVersionCompatibility(expectedVersion, out string versionReason))
            {
                return AiFeatureEncodingResult.Fallback(windowKind, fallbackKind, versionReason, safeDefaultOptionId);
            }

            if (visibleContext == null)
            {
                return AiFeatureEncodingResult.Fallback(
                    windowKind,
                    fallbackKind,
                    "MISSING_VISIBLE_CONTEXT",
                    safeDefaultOptionId);
            }

            if (encodingContext != null &&
                encodingContext.DiscardTsumogiriFlags.Count != 0 &&
                encodingContext.DiscardTsumogiriFlags.Count != visibleContext.VisibleDiscards.Count)
            {
                return AiFeatureEncodingResult.Fallback(
                    windowKind,
                    fallbackKind,
                    "INVALID_ENCODING_CONTEXT",
                    safeDefaultOptionId);
            }

            if (opportunity.IsOfferChoice && opportunity.Options.Count == 0)
            {
                return AiFeatureEncodingResult.Fallback(
                    windowKind,
                    fallbackKind,
                    "CHEAT_OFFER_EMPTY",
                    safeDefaultOptionId);
            }

            EncodeStyle(output.CharacterStyle, style);

            IReadOnlyList<AiTileMarkGroupFacts> activeGroups =
                encodingContext != null && encodingContext.ActiveTileMarkGroups.Count > 0
                    ? encodingContext.ActiveTileMarkGroups
                    : opportunity.ActiveTileMarkGroups;

            Span<TileId> handBuffer = stackalloc TileId[14];
            Span<int> doraHits = stackalloc int[TileTypes];
            EncodeBoard(
                output.BoardFeatures,
                viewerSeat: opportunity.Seat,
                dealerSeat: visibleContext.DealerSeat,
                roundWind: visibleContext.RoundWind,
                roundNumber: encodingContext?.RoundNumber ?? 0,
                honbaSticks: encodingContext?.HonbaSticks ?? 0,
                riichiSticks: encodingContext?.RiichiSticks ?? 0,
                remainingWallCount: visibleContext.RemainingWallCount,
                phase: encodingContext?.Phase ?? RoundPhase.CheatWindow,
                scores: visibleContext.Scores,
                myHandTileIds: visibleContext.OwnHandTileIds,
                myDrawnTileId: visibleContext.OwnDrawnTileId,
                ownMelds: visibleContext.OwnMelds,
                visibleMelds: visibleContext.VisibleMelds,
                visibleDiscards: visibleContext.VisibleDiscards,
                discardTsumogiriFlags: encodingContext?.DiscardTsumogiriFlags,
                visibleDoraIndicators: visibleContext.VisibleDoraIndicators,
                lastDiscard: encodingContext?.LastDiscard,
                seatRiichi: encodingContext?.SeatRiichi,
                selfRiichi: visibleContext.IsRiichi,
                concealedKanCounts: encodingContext?.ConcealedKanCounts,
                selfFuriten: encodingContext != null && encodingContext.SelfFuriten,
                activeTileMarkGroups: activeGroups,
                cheatOpportunity: opportunity,
                handBuffer: handBuffer,
                out int handCount,
                doraHits: doraHits,
                out int activeVisibleMarks);

            ReadOnlySpan<TileId> handSpan = handBuffer.Slice(0, handCount);
            AiCheatPolicy effectivePolicy = policy ?? DefaultDisabledCheatPolicy;
            int clampedSpent = spentThisRound < 0 ? 0 : spentThisRound;
            bool isTakeover = encodingContext != null && encodingContext.IsTakeoverSeat;
            string characterId = !string.IsNullOrWhiteSpace(visibleContext.CharacterId)
                ? visibleContext.CharacterId
                : (encodingContext?.CharacterId ?? PlayerCharacterIds.Player);
            int traitsVersion = encodingContext?.CharacterTraitsVersion ?? SupportedCharacterTraitsVersion;

            EncodeCheatContext(
                output.CheatContext,
                opportunity,
                activeGroups.Count,
                activeVisibleMarks,
                effectivePolicy,
                clampedSpent,
                characterId,
                traitsVersion,
                isTakeover);

            IReadOnlyList<AiCheatOption> options = opportunity.Options;
            if (options.Count > CheatMaxRealOptions)
            {
                return AiFeatureEncodingResult.Fallback(
                    windowKind,
                    fallbackKind,
                    "CHEAT_CAPACITY_OVERFLOW",
                    safeDefaultOptionId);
            }

            if (HasUnknownCapability(options))
            {
                return AiFeatureEncodingResult.Fallback(
                    windowKind,
                    fallbackKind,
                    "UNKNOWN_CAPABILITY",
                    safeDefaultOptionId);
            }

            int activeCount = EncodeCheatOptions(
                output.CheatOptionFeatures,
                output.CheatOptionMask,
                opportunity,
                options,
                handSpan,
                doraHits,
                activeGroups.Count,
                effectivePolicy,
                clampedSpent,
                isTakeover);

            return AiFeatureEncodingResult.Success(windowKind, activeCount, safeDefaultOptionId);
        }

        /// <summary>
        /// Recovers the original captured <see cref="LegalActionOption"/> at
        /// <paramref name="selectedIndex"/> without reconstructing from tile types.
        /// </summary>
        public static LegalActionOption ResolveOrdinaryCandidate(
            AiObservation observation,
            int selectedIndex)
        {
            if (observation == null)
            {
                throw new ArgumentNullException(nameof(observation));
            }

            if (selectedIndex < 0 ||
                selectedIndex >= OrdinaryMaxActions ||
                selectedIndex >= observation.LegalActions.Count)
            {
                throw new ArgumentOutOfRangeException(
                    nameof(selectedIndex),
                    selectedIndex,
                    "Selected ordinary index is out of range of the captured candidate list.");
            }

            return observation.LegalActions[selectedIndex];
        }

        /// <summary>
        /// Attempts to recover the original captured <see cref="LegalActionOption"/> at
        /// <paramref name="selectedIndex"/> if it is unmasked in <paramref name="legalActionMask"/>.
        /// </summary>
        public static bool TryResolveOrdinaryCandidate(
            AiObservation observation,
            ReadOnlySpan<float> legalActionMask,
            int selectedIndex,
            out LegalActionOption? option)
        {
            if (observation == null)
            {
                throw new ArgumentNullException(nameof(observation));
            }

            if (legalActionMask.Length != LegalActionMaskLength ||
                selectedIndex < 0 ||
                selectedIndex >= OrdinaryMaxActions ||
                selectedIndex >= observation.LegalActions.Count ||
                legalActionMask[selectedIndex] != 1.0f)
            {
                option = null;
                return false;
            }

            option = observation.LegalActions[selectedIndex];
            return true;
        }

        /// <summary>
        /// Recovers the original captured <see cref="AiCheatOption"/> at
        /// <paramref name="selectedSlot"/> (<c>0</c> returns <c>null</c> only for optional
        /// activation; <c>s &gt;= 1</c> returns <c>Options[s - 1]</c> verbatim).
        /// </summary>
        public static AiCheatOption? ResolveCheatCandidate(
            AiCheatOpportunity opportunity,
            int selectedSlot)
        {
            if (opportunity == null)
            {
                throw new ArgumentNullException(nameof(opportunity));
            }

            if (selectedSlot < 0 || selectedSlot >= CheatTotalSlots)
            {
                throw new ArgumentOutOfRangeException(
                    nameof(selectedSlot),
                    selectedSlot,
                    "Selected cheat slot must be in 0..64.");
            }

            if (selectedSlot == 0)
            {
                if (opportunity.IsOfferChoice)
                {
                    throw new InvalidOperationException(
                        "Slot 0 (skip) is forbidden on an already-paid cheat offer.");
                }

                return null;
            }

            int optIndex = selectedSlot - 1;
            if (optIndex >= opportunity.Options.Count)
            {
                throw new ArgumentOutOfRangeException(
                    nameof(selectedSlot),
                    selectedSlot,
                    "Selected cheat slot exceeds captured option count.");
            }

            return opportunity.Options[optIndex];
        }

        /// <summary>
        /// Attempts to recover the original captured <see cref="AiCheatOption"/> at
        /// <paramref name="selectedSlot"/> when unmasked in <paramref name="cheatOptionMask"/>.
        /// </summary>
        public static bool TryResolveCheatCandidate(
            AiCheatOpportunity opportunity,
            ReadOnlySpan<float> cheatOptionMask,
            int selectedSlot,
            out AiCheatOption? option)
        {
            if (opportunity == null)
            {
                throw new ArgumentNullException(nameof(opportunity));
            }

            if (cheatOptionMask.Length != CheatOptionMaskLength ||
                selectedSlot < 0 ||
                selectedSlot >= CheatTotalSlots ||
                cheatOptionMask[selectedSlot] != 1.0f)
            {
                option = null;
                return false;
            }

            if (selectedSlot == 0)
            {
                if (opportunity.IsOfferChoice)
                {
                    option = null;
                    return false;
                }

                option = null;
                return true;
            }

            int optIndex = selectedSlot - 1;
            if (optIndex >= opportunity.Options.Count)
            {
                option = null;
                return false;
            }

            option = opportunity.Options[optIndex];
            return true;
        }

        /// <summary>
        /// Finds the authoritative <c>IsSafeDefault == true</c> option id over the full
        /// untruncated <paramref name="options"/> list (or <c>null</c> if none is marked).
        /// </summary>
        public static string? FindSafeDefaultOptionId(IReadOnlyList<AiCheatOption> options)
        {
            if (options == null)
            {
                return null;
            }

            for (int i = 0; i < options.Count; i++)
            {
                if (options[i].IsSafeDefault)
                {
                    return options[i].OptionId;
                }
            }

            return null;
        }

        private static bool CheckVersionCompatibility(
            AiTensorContractVersion? expectedVersion,
            out string reasonCode)
        {
            if (!expectedVersion.HasValue)
            {
                reasonCode = string.Empty;
                return true;
            }

            AiTensorContractVersion ver = expectedVersion.Value;
            if (!string.Equals(ver.SchemaVersion, SchemaVersion, StringComparison.Ordinal))
            {
                reasonCode = "SCHEMA_VERSION_INCOMPATIBLE";
                return false;
            }

            if (ver.LayoutVersion != LayoutVersion)
            {
                reasonCode = "LAYOUT_VERSION_INCOMPATIBLE";
                return false;
            }

            if (ver.FeatureVersion != FeatureVersion)
            {
                reasonCode = "FEATURE_VERSION_INCOMPATIBLE";
                return false;
            }

            if (ver.CapabilityContractVersion != CapabilityContractVersion)
            {
                reasonCode = "CAPABILITY_VERSION_INCOMPATIBLE";
                return false;
            }

            reasonCode = string.Empty;
            return true;
        }

        private static void EncodeStyle(Span<float> styleOut, CharacterStyle? style)
        {
            CharacterStyle effective = style ?? CharacterStyle.Neutral;
            styleOut[0] = CanonicalZero((float)effective.Aggression);
            styleOut[1] = CanonicalZero((float)effective.MeldTendency);
            styleOut[2] = CanonicalZero((float)effective.FlushTendency);
            styleOut[3] = CanonicalZero((float)effective.Defense);
            styleOut[4] = CanonicalZero((float)effective.CheatAggression);
        }

        private static void EncodeBoard(
            Span<float> board,
            int viewerSeat,
            int dealerSeat,
            int roundWind,
            int roundNumber,
            int honbaSticks,
            int riichiSticks,
            int remainingWallCount,
            RoundPhase phase,
            IReadOnlyList<long> scores,
            IReadOnlyList<TileId> myHandTileIds,
            TileId? myDrawnTileId,
            IReadOnlyList<AiVisibleMeld>? ownMelds,
            IReadOnlyList<AiVisibleMeld>? visibleMelds,
            IReadOnlyList<AiVisibleDiscard> visibleDiscards,
            IReadOnlyList<bool>? discardTsumogiriFlags,
            IReadOnlyList<TileId> visibleDoraIndicators,
            TileId? lastDiscard,
            IReadOnlyList<bool>? seatRiichi,
            bool selfRiichi,
            IReadOnlyList<int>? concealedKanCounts,
            bool selfFuriten,
            IReadOnlyList<AiTileMarkGroupFacts>? activeTileMarkGroups,
            AiCheatOpportunity? cheatOpportunity,
            Span<TileId> handBuffer,
            out int handCount,
            Span<int> doraHits,
            out int activeVisibleMarks)
        {
            Span<bool> seen = stackalloc bool[TileId.Count];
            seen.Clear();

            Span<bool> handSeen = stackalloc bool[TileId.Count];
            handSeen.Clear();

            handCount = 0;
            for (int i = 0; i < myHandTileIds.Count; i++)
            {
                TileId tile = myHandTileIds[i];
                if (!handSeen[tile.Value])
                {
                    handSeen[tile.Value] = true;
                    seen[tile.Value] = true;
                    if (handCount < handBuffer.Length)
                    {
                        handBuffer[handCount++] = tile;
                    }
                }
            }

            if (myDrawnTileId.HasValue)
            {
                TileId drawn = myDrawnTileId.Value;
                if (!handSeen[drawn.Value])
                {
                    handSeen[drawn.Value] = true;
                    seen[drawn.Value] = true;
                    if (handCount < handBuffer.Length)
                    {
                        handBuffer[handCount++] = drawn;
                    }
                }
            }

            Span<int> handCounts = stackalloc int[TileTypes];
            handCounts.Clear();
            for (int i = 0; i < handCount; i++)
            {
                TileId t = handBuffer[i];
                handCounts[t.TypeIndex]++;
                if (t.IsRedFive)
                {
                    board[(4 * TileTypes) + t.TypeIndex] = 1.0f;
                }
            }

            for (int t = 0; t < TileTypes; t++)
            {
                int count = handCounts[t];
                for (int k = 0; k < 4; k++)
                {
                    if (count >= k + 1)
                    {
                        board[(k * TileTypes) + t] = 1.0f;
                    }
                }
            }

            if (myDrawnTileId.HasValue)
            {
                TileId d = myDrawnTileId.Value;
                board[(5 * TileTypes) + d.TypeIndex] = 1.0f;
                if (d.IsRedFive)
                {
                    board[(6 * TileTypes) + d.TypeIndex] = 1.0f;
                }
            }

            // Melds (deduplicate physical tile ids across ownMelds and visibleMelds) BEFORE tile marks so
            // ExposedMeld mark checks validate strictly against already-populated authorized melds.
            Span<bool> meldTileSeen = stackalloc bool[TileId.Count];
            meldTileSeen.Clear();
            Span<int> meldCounts = stackalloc int[4 * TileTypes];
            meldCounts.Clear();

            IReadOnlyList<AiVisibleMeld> ownList = ownMelds ?? EmptyMelds;
            for (int m = 0; m < ownList.Count; m++)
            {
                AiVisibleMeld meld = ownList[m];
                int r = RelSeat(meld.Seat, viewerSeat);
                IReadOnlyList<TileId> tiles = meld.Tiles;
                for (int j = 0; j < tiles.Count; j++)
                {
                    TileId tile = tiles[j];
                    if (!meldTileSeen[tile.Value])
                    {
                        meldTileSeen[tile.Value] = true;
                        seen[tile.Value] = true;
                        meldCounts[(r * TileTypes) + tile.TypeIndex]++;
                        if (tile.IsRedFive)
                        {
                            board[((12 + r) * TileTypes) + tile.TypeIndex] = 1.0f;
                        }
                    }
                }
            }

            IReadOnlyList<AiVisibleMeld> visList = visibleMelds ?? EmptyMelds;
            for (int m = 0; m < visList.Count; m++)
            {
                AiVisibleMeld meld = visList[m];
                int r = RelSeat(meld.Seat, viewerSeat);
                IReadOnlyList<TileId> tiles = meld.Tiles;
                for (int j = 0; j < tiles.Count; j++)
                {
                    TileId tile = tiles[j];
                    if (!meldTileSeen[tile.Value])
                    {
                        meldTileSeen[tile.Value] = true;
                        seen[tile.Value] = true;
                        meldCounts[(r * TileTypes) + tile.TypeIndex]++;
                        if (tile.IsRedFive)
                        {
                            board[((12 + r) * TileTypes) + tile.TypeIndex] = 1.0f;
                        }
                    }
                }
            }

            for (int r = 0; r < 4; r++)
            {
                for (int t = 0; t < TileTypes; t++)
                {
                    int cnt = meldCounts[(r * TileTypes) + t];
                    if (cnt > 0)
                    {
                        board[((8 + r) * TileTypes) + t] = cnt / 4.0f;
                    }
                }
            }

            activeVisibleMarks = 0;
            if (activeTileMarkGroups != null && activeTileMarkGroups.Count > 0)
            {
                Span<int> ownMarked = stackalloc int[TileTypes];
                ownMarked.Clear();
                Span<int> oppMarked = stackalloc int[4 * TileTypes];
                oppMarked.Clear();

                for (int g = 0; g < activeTileMarkGroups.Count; g++)
                {
                    IReadOnlyList<AiMarkedTileFacts> groupTiles = activeTileMarkGroups[g].Tiles;
                    for (int t = 0; t < groupTiles.Count; t++)
                    {
                        AiMarkedTileFacts m = groupTiles[t];
                        if (m.Area == AiTileMarkArea.NotVisible)
                        {
                            continue;
                        }

                        if (m.Area == AiTileMarkArea.ExposedMeld && !meldTileSeen[m.TileId])
                        {
                            // Undisclosed opponent ClosedKan tiles are excluded from VisibleMelds
                            // and must never enter seen/unseen counts or mark counts via TileMark leaks.
                            continue;
                        }

                        activeVisibleMarks++;
                        seen[m.TileId] = true;
                        int typeIdx = m.TileId >> 2;
                        if (m.Area == AiTileMarkArea.OwnHand && m.Seat == viewerSeat)
                        {
                            ownMarked[typeIdx]++;
                        }
                        else if (m.Area == AiTileMarkArea.OpponentHand && m.Seat.HasValue && m.Seat.Value != viewerSeat)
                        {
                            int rel = RelSeat(m.Seat.Value, viewerSeat);
                            oppMarked[(rel * TileTypes) + typeIdx]++;
                        }
                    }
                }

                for (int t = 0; t < TileTypes; t++)
                {
                    if (ownMarked[t] > 0)
                    {
                        board[(7 * TileTypes) + t] = ownMarked[t] / 4.0f;
                    }

                    for (int r = 1; r <= 3; r++)
                    {
                        int oppCnt = oppMarked[(r * TileTypes) + t];
                        if (oppCnt > 0)
                        {
                            board[((44 + r) * TileTypes) + t] = oppCnt / 4.0f;
                        }
                    }
                }
            }

            // Discards (river channels 16..39).
            Span<int> riverIdx = stackalloc int[4];
            riverIdx.Clear();
            Span<int> riverCounts = stackalloc int[4 * TileTypes];
            riverCounts.Clear();
            bool hasTsumogiri = discardTsumogiriFlags != null && discardTsumogiriFlags.Count == visibleDiscards.Count;

            for (int i = 0; i < visibleDiscards.Count; i++)
            {
                AiVisibleDiscard disc = visibleDiscards[i];
                int r = RelSeat(disc.Seat, viewerSeat);
                int idx = riverIdx[r]++;
                TileId tile = disc.Tile;
                seen[tile.Value] = true;
                int typeIdx = tile.TypeIndex;
                int baseCh = 16 + (r * 6);
                riverCounts[(r * TileTypes) + typeIdx]++;
                float rec = Clamp((idx + 1) / 24.0f, 0.0f, 1.0f);
                if (rec > board[((baseCh + 1) * TileTypes) + typeIdx])
                {
                    board[((baseCh + 1) * TileTypes) + typeIdx] = rec;
                }

                if (disc.IsClaimed)
                {
                    board[((baseCh + 2) * TileTypes) + typeIdx] = 1.0f;
                }

                if (disc.IsRiichi)
                {
                    board[((baseCh + 3) * TileTypes) + typeIdx] = 1.0f;
                }

                board[((baseCh + 4) * TileTypes) + typeIdx] =
                    (hasTsumogiri && discardTsumogiriFlags![i]) ? 1.0f : 0.0f;

                if (tile.IsRedFive)
                {
                    board[((baseCh + 5) * TileTypes) + typeIdx] = 1.0f;
                }
            }

            for (int r = 0; r < 4; r++)
            {
                int baseCh = 16 + (r * 6);
                for (int t = 0; t < TileTypes; t++)
                {
                    int cnt = riverCounts[(r * TileTypes) + t];
                    if (cnt > 0)
                    {
                        board[(baseCh * TileTypes) + t] = cnt / 4.0f;
                    }
                }
            }

            // Dora indicators (channels 40..41), strictly using TileFacts.DoraIndicatorTarget.
            Span<int> doraIndCounts = stackalloc int[TileTypes];
            doraIndCounts.Clear();
            doraHits.Clear();
            for (int i = 0; i < visibleDoraIndicators.Count; i++)
            {
                TileId ind = visibleDoraIndicators[i];
                seen[ind.Value] = true;
                doraIndCounts[ind.TypeIndex]++;
                doraHits[TileFacts.DoraIndicatorTarget(ind.TypeIndex)]++;
            }

            for (int t = 0; t < TileTypes; t++)
            {
                if (doraIndCounts[t] > 0)
                {
                    board[(40 * TileTypes) + t] = doraIndCounts[t] / 4.0f;
                }

                if (doraHits[t] > 0)
                {
                    board[(41 * TileTypes) + t] = Clamp(doraHits[t] / 5.0f, 0.0f, 1.0f);
                }
            }

            // Authorized cheat offer preview tiles (channel 48 & unseen dedup).
            if (cheatOpportunity != null && cheatOpportunity.IsOfferChoice)
            {
                if (cheatOpportunity.SleeveFirstTileId.HasValue)
                {
                    seen[cheatOpportunity.SleeveFirstTileId.Value.Value] = true;
                }

                if (cheatOpportunity.SleeveSecondTileId.HasValue)
                {
                    seen[cheatOpportunity.SleeveSecondTileId.Value.Value] = true;
                }

                if (cheatOpportunity.SleeveThirdTileId.HasValue)
                {
                    seen[cheatOpportunity.SleeveThirdTileId.Value.Value] = true;
                }

                IReadOnlyList<AiBeamSwapCandidateFacts> beamCands = cheatOpportunity.BeamCandidates;
                if (beamCands.Count > 0)
                {
                    Span<int> beamMarkedTypes = stackalloc int[TileTypes];
                    beamMarkedTypes.Clear();
                    for (int i = 0; i < beamCands.Count; i++)
                    {
                        AiBeamSwapCandidateFacts bc = beamCands[i];
                        if (bc.Marked && bc.TileId.HasValue)
                        {
                            int tid = bc.TileId.Value;
                            seen[tid] = true;
                            beamMarkedTypes[tid >> 2]++;
                        }
                    }

                    for (int t = 0; t < TileTypes; t++)
                    {
                        if (beamMarkedTypes[t] > 0)
                        {
                            board[(48 * TileTypes) + t] = beamMarkedTypes[t] / 4.0f;
                        }
                    }
                }
            }

            // Unseen tile counts (channel 42).
            Span<int> seenTypes = stackalloc int[TileTypes];
            seenTypes.Clear();
            for (int id = 0; id < TileId.Count; id++)
            {
                if (seen[id])
                {
                    seenTypes[id >> 2]++;
                }
            }

            for (int t = 0; t < TileTypes; t++)
            {
                board[(42 * TileTypes) + t] = (4 - seenTypes[t]) / 4.0f;
            }

            // Last discard (channels 43..44).
            if (lastDiscard.HasValue)
            {
                TileId ld = lastDiscard.Value;
                board[(43 * TileTypes) + ld.TypeIndex] = 1.0f;
                if (ld.IsRedFive)
                {
                    board[(44 * TileTypes) + ld.TypeIndex] = 1.0f;
                }
            }

            // Global & per-seat broadcast scalars (channels 49..75).
            if (roundWind >= 1 && roundWind <= 3)
            {
                Broadcast(board, 48 + roundWind, 1.0f);
            }

            int seatWind = ((viewerSeat - dealerSeat + 4) % 4) + 1;
            Broadcast(board, 51 + seatWind, 1.0f);
            Broadcast(board, 56, Clamp(roundNumber / 3.0f, 0.0f, 1.0f));
            Broadcast(board, 57, Clamp(honbaSticks / 8.0f, 0.0f, 1.0f));
            Broadcast(board, 58, Clamp(riichiSticks / 8.0f, 0.0f, 1.0f));
            Broadcast(board, 59, Clamp(remainingWallCount / 70.0f, 0.0f, 1.0f));

            if (scores.Count == 4)
            {
                long selfScore = scores[viewerSeat];
                Broadcast(board, 60, Clamp((selfScore - 25000.0f) / 50000.0f, -2.0f, 2.0f));
                for (int r = 1; r <= 3; r++)
                {
                    long otherScore = scores[(viewerSeat + r) % 4];
                    Broadcast(board, 60 + r, Clamp((otherScore - selfScore) / 50000.0f, -2.0f, 2.0f));
                }
            }

            bool hasSeatRiichi = seatRiichi != null && seatRiichi.Count == 4;
            bool hasClosedKanCounts = concealedKanCounts != null && concealedKanCounts.Count == 4;
            for (int r = 0; r < 4; r++)
            {
                int abs = (viewerSeat + r) % 4;
                bool isRiichi = (r == 0 && selfRiichi) || (hasSeatRiichi && seatRiichi![abs]);
                if (isRiichi)
                {
                    Broadcast(board, 64 + r, 1.0f);
                }

                if (hasClosedKanCounts && concealedKanCounts![abs] > 0)
                {
                    Broadcast(board, 68 + r, Clamp(concealedKanCounts[abs] / 4.0f, 0.0f, 1.0f));
                }
            }

            if (phase == RoundPhase.Draw ||
                phase == RoundPhase.KanDraw ||
                phase == RoundPhase.CheatWindow ||
                phase == RoundPhase.Discard)
            {
                Broadcast(board, 72, 1.0f);
            }
            else if (phase == RoundPhase.ResponseWindow)
            {
                Broadcast(board, 73, 1.0f);
            }
            else if (phase == RoundPhase.ChankanWindow)
            {
                Broadcast(board, 74, 1.0f);
            }

            if (selfFuriten)
            {
                Broadcast(board, 75, 1.0f);
            }
        }

        private static bool TryEncodeLegalActions(
            Span<float> ordFeat,
            Span<float> ordMask,
            IReadOnlyList<LegalActionOption> legalActions,
            BasicAiContext basic,
            TileId? drawnTile,
            ReadOnlySpan<int> doraHits,
            out string errorCode)
        {
            for (int idx = 0; idx < legalActions.Count; idx++)
            {
                LegalActionOption action = legalActions[idx];
                int row = idx * OrdinaryFeatureDim;
                LegalActionKind kind = action.Kind;
                BasicKanKind? kanKind = null;
                bool isNineTerminals = false;

                switch (kind)
                {
                    case LegalActionKind.Pass:
                        ordFeat[row + 0] = 1.0f;
                        break;
                    case LegalActionKind.Discard:
                        ordFeat[row + 1] = 1.0f;
                        break;
                    case LegalActionKind.Tsumo:
                        ordFeat[row + 2] = 1.0f;
                        break;
                    case LegalActionKind.Ron:
                        ordFeat[row + 3] = 1.0f;
                        break;
                    case LegalActionKind.Chi:
                        ordFeat[row + 4] = 1.0f;
                        break;
                    case LegalActionKind.Pon:
                        ordFeat[row + 5] = 1.0f;
                        break;
                    case LegalActionKind.Kan:
                        if (!basic.TryGetFacts(action, out BasicCandidateFacts kanFacts) || !kanFacts.KanKind.HasValue)
                        {
                            errorCode = "MISSING_CANDIDATE_FACTS";
                            return false;
                        }

                        kanKind = kanFacts.KanKind.Value;
                        if (kanKind.Value == BasicKanKind.Closed)
                        {
                            ordFeat[row + 6] = 1.0f;
                        }
                        else if (kanKind.Value == BasicKanKind.Open)
                        {
                            ordFeat[row + 7] = 1.0f;
                        }
                        else if (kanKind.Value == BasicKanKind.Added)
                        {
                            ordFeat[row + 8] = 1.0f;
                        }
                        else
                        {
                            errorCode = "UNSUPPORTED_KAN_KIND";
                            return false;
                        }

                        break;
                    case LegalActionKind.Riichi:
                        ordFeat[row + 9] = 1.0f;
                        break;
                    case LegalActionKind.Draw:
                        ordFeat[row + 10] = 1.0f;
                        break;
                    case LegalActionKind.Other:
                        if (!basic.TryGetFacts(action, out BasicCandidateFacts otherFacts))
                        {
                            errorCode = "MISSING_CANDIDATE_FACTS";
                            return false;
                        }

                        isNineTerminals = otherFacts.IsAbortiveDraw;
                        ordFeat[row + (isNineTerminals ? 11 : 12)] = 1.0f;
                        break;
                    default:
                        errorCode = "UNSUPPORTED_LEGAL_ACTION_KIND";
                        return false;
                }

                IReadOnlyList<TileId> tiles = action.Tiles;
                TileId? primary = action.Tile.HasValue
                    ? action.Tile
                    : (tiles.Count > 0 ? tiles[0] : (TileId?)null);

                if (primary.HasValue)
                {
                    TileId pt = primary.Value;
                    ordFeat[row + 13] = (pt.TypeIndex + 1) / 34.0f;
                    if (pt.IsRedFive)
                    {
                        ordFeat[row + 14] = 1.0f;
                    }

                    if ((kind == LegalActionKind.Discard || kind == LegalActionKind.Riichi) &&
                        drawnTile.HasValue &&
                        pt.Value == drawnTile.Value.Value)
                    {
                        ordFeat[row + 15] = 1.0f;
                    }

                    ordFeat[row + 16] = Clamp((doraHits[pt.TypeIndex] + (pt.IsRedFive ? 1 : 0)) / 5.0f, 0.0f, 1.0f);
                    ordFeat[row + 17] = (SuitGroup(pt.TypeIndex) + 1) / 5.0f;
                }

                if (kind == LegalActionKind.Chi && tiles.Count == 3)
                {
                    TileId called = tiles[0];
                    TileId cA = tiles[1];
                    TileId cB = tiles[2];
                    int minT = cA.TypeIndex < cB.TypeIndex ? cA.TypeIndex : cB.TypeIndex;
                    int maxT = cA.TypeIndex > cB.TypeIndex ? cA.TypeIndex : cB.TypeIndex;
                    ordFeat[row + 18] = (minT + 1) / 34.0f;
                    ordFeat[row + 19] = (maxT + 1) / 34.0f;
                    ordFeat[row + 20] = ((cA.IsRedFive ? 1 : 0) + (cB.IsRedFive ? 1 : 0)) / 2.0f;
                    ordFeat[row + 21] = called.TypeIndex < minT ? 0.25f : (called.TypeIndex > maxT ? 0.75f : 0.50f);
                    ordFeat[row + 22] = 0.50f;
                }
                else if (kind == LegalActionKind.Pon && tiles.Count == 3)
                {
                    TileId cA = tiles[1];
                    TileId cB = tiles[2];
                    ordFeat[row + 18] = (cA.TypeIndex + 1) / 34.0f;
                    ordFeat[row + 19] = (cB.TypeIndex + 1) / 34.0f;
                    ordFeat[row + 20] = ((cA.IsRedFive ? 1 : 0) + (cB.IsRedFive ? 1 : 0)) / 2.0f;
                    ordFeat[row + 22] = 0.50f;
                }
                else if (kind == LegalActionKind.Kan && kanKind == BasicKanKind.Open && tiles.Count == 4)
                {
                    TileId cA = tiles[1];
                    ordFeat[row + 18] = (cA.TypeIndex + 1) / 34.0f;
                    ordFeat[row + 19] = (cA.TypeIndex + 1) / 34.0f;
                    int rc = 0;
                    for (int j = 1; j < 4; j++)
                    {
                        if (tiles[j].IsRedFive)
                        {
                            rc++;
                        }
                    }

                    ordFeat[row + 20] = rc / 2.0f;
                    ordFeat[row + 22] = 0.75f;
                }
                else if (kind == LegalActionKind.Kan && kanKind == BasicKanKind.Closed && tiles.Count == 4)
                {
                    TileId t0 = tiles[0];
                    ordFeat[row + 18] = (t0.TypeIndex + 1) / 34.0f;
                    ordFeat[row + 19] = (t0.TypeIndex + 1) / 34.0f;
                    bool hasRed5 = false;
                    bool usesDrawn = false;
                    for (int j = 0; j < 4; j++)
                    {
                        TileId tj = tiles[j];
                        if (tj.IsRedFive)
                        {
                            hasRed5 = true;
                        }

                        if (drawnTile.HasValue && tj.Value == drawnTile.Value.Value)
                        {
                            usesDrawn = true;
                        }
                    }

                    ordFeat[row + 20] = hasRed5 ? 0.5f : 0.0f;
                    ordFeat[row + 22] = 1.0f;
                    if (usesDrawn)
                    {
                        ordFeat[row + 23] = 1.0f;
                    }
                }
                else if (kind == LegalActionKind.Kan && kanKind == BasicKanKind.Added && primary.HasValue)
                {
                    ordFeat[row + 18] = (primary.Value.TypeIndex + 1) / 34.0f;
                    ordFeat[row + 20] = primary.Value.IsRedFive ? 0.5f : 0.0f;
                    ordFeat[row + 22] = 0.25f;
                    if (drawnTile.HasValue && primary.Value.Value == drawnTile.Value.Value)
                    {
                        ordFeat[row + 23] = 1.0f;
                    }
                }

                ordMask[idx] = 1.0f;
            }

            errorCode = string.Empty;
            return true;
        }

        private static void EncodeCheatContext(
            Span<float> ctx,
            AiCheatOpportunity opportunity,
            int activeMarkGroupCount,
            int activeVisibleMarks,
            AiCheatPolicy policy,
            int spentThisRound,
            string characterId,
            int characterTraitsVersion,
            bool isTakeover)
        {
            bool isOffer = opportunity.IsOfferChoice;
            bool isSleeveOffer = isOffer &&
                (opportunity.SleeveFirstTileId.HasValue || opportunity.SleeveDrawKind.HasValue);
            bool isBeamOffer = isOffer && !isSleeveOffer &&
                (opportunity.BeamWindow.HasValue || opportunity.BeamCandidates.Count > 0);

            int pts = opportunity.CheatPoints;
            int reserve = policy.ReservePoints;
            int maxSpend = policy.MaxSpendPerRound;

            ctx[0] = 1.0f;
            ctx[1] = isOffer ? 1.0f : 0.0f;
            ctx[2] = !isOffer ? 1.0f : 0.0f;
            ctx[3] = isSleeveOffer ? 1.0f : 0.0f;
            ctx[4] = isBeamOffer ? 1.0f : 0.0f;
            ctx[5] = Clamp(pts / 100.0f, 0.0f, 4.0f);
            ctx[6] = Clamp(spentThisRound / 60.0f, 0.0f, 4.0f);
            ctx[7] = Clamp(((long)pts - reserve) / 100.0f, -1.0f, 4.0f);
            ctx[8] = Clamp(((long)maxSpend - spentThisRound) / 60.0f, 0.0f, 4.0f);
            ctx[9] = Clamp(activeMarkGroupCount / 3.0f, 0.0f, 1.0f);
            ctx[10] = Clamp(activeVisibleMarks / 12.0f, 0.0f, 1.0f);
            ctx[11] = Clamp(opportunity.MarkableHandTileIds.Count / 14.0f, 0.0f, 1.0f);
            ctx[12] = (string.Equals(characterId, PlayerCharacterIds.Octopus, StringComparison.Ordinal) &&
                       characterTraitsVersion == SupportedCharacterTraitsVersion)
                ? 1.0f
                : 0.0f;
            ctx[13] = opportunity.SleeveDrawKind == AiSleeveBloomDrawKind.Normal ? 1.0f : 0.0f;
            ctx[14] = opportunity.SleeveDrawKind == AiSleeveBloomDrawKind.Rinshan ? 1.0f : 0.0f;
            ctx[15] = (isSleeveOffer && opportunity.SleeveThirdTileId.HasValue) ? 1.0f : 0.0f;
            ctx[16] = opportunity.BeamWindow == AiBeamSwapWindow.Wall ? 1.0f : 0.0f;
            ctx[17] = opportunity.BeamWindow == AiBeamSwapWindow.DeadWall ? 1.0f : 0.0f;

            if (isBeamOffer && opportunity.BeamCandidates.Count > 0)
            {
                int markedCount = 0;
                IReadOnlyList<AiBeamSwapCandidateFacts> beamCands = opportunity.BeamCandidates;
                for (int i = 0; i < beamCands.Count; i++)
                {
                    if (beamCands[i].Marked)
                    {
                        markedCount++;
                    }
                }

                ctx[18] = CanonicalZero((float)markedCount / beamCands.Count);
            }

            ctx[19] = isTakeover ? 1.0f : 0.0f;
        }

        private static bool HasUnknownCapability(IReadOnlyList<AiCheatOption> options)
        {
            for (int i = 0; i < options.Count; i++)
            {
                string cap = options[i].CapabilityId;
                if (!string.Equals(cap, CapabilityTileMark, StringComparison.Ordinal) &&
                    !string.Equals(cap, CapabilitySleeveBloom, StringComparison.Ordinal) &&
                    !string.Equals(cap, CapabilityBeamSwap, StringComparison.Ordinal) &&
                    !string.Equals(cap, CapabilityNone, StringComparison.Ordinal))
                {
                    return true;
                }
            }

            return false;
        }

        private static int EncodeCheatOptions(
            Span<float> optFeat,
            Span<float> optMask,
            AiCheatOpportunity opportunity,
            IReadOnlyList<AiCheatOption> options,
            ReadOnlySpan<TileId> handSpan,
            ReadOnlySpan<int> doraHits,
            int markGroupCount,
            AiCheatPolicy policy,
            int spentThisRound,
            bool isTakeover)
        {
            int activeCount = 0;
            bool isOffer = opportunity.IsOfferChoice;
            if (!isOffer)
            {
                optMask[0] = 1.0f;
                optFeat[0] = 1.0f;
                optFeat[11] = 1.0f;
                optFeat[13] = 1.0f;
                activeCount++;
            }

            int shBefore = handSpan.Length > 0 ? AiShantenCalculator.CalculateBestPostDiscardShanten(handSpan) : 8;
            long spendable = Math.Max(0L, (long)opportunity.CheatPoints - policy.ReservePoints);
            TileId? sleeveFirst = opportunity.SleeveFirstTileId;
            Span<TileId> replacedHand = stackalloc TileId[15];

            for (int optIdx = 0; optIdx < options.Count; optIdx++)
            {
                int slot = optIdx + 1;
                AiCheatOption opt = options[optIdx];
                string cap = opt.CapabilityId;
                int cost = opt.Cost;

                bool affordable = isOffer || cost == 0 ||
                    (cost <= opportunity.CheatPoints &&
                     cost <= spendable &&
                     ((long)spentThisRound + cost) <= policy.MaxSpendPerRound);
                bool eligible = isOffer ||
                    (policy.Allows(cap) && affordable && (!isTakeover || policy.TakeoverMaySpend));

                if (!eligible)
                {
                    continue;
                }

                optMask[slot] = 1.0f;
                activeCount++;
                int row = slot * CheatFeatureDim;
                string optId = opt.OptionId;
                bool safeDef = opt.IsSafeDefault;
                bool isOptOffer = opt.IsOfferChoice;
                AiBeamSwapSlotFacts? targetSlot = opt.TargetSlot;
                bool targetMarked = opt.TargetMarked;
                TileId? targetTile = opt.TargetTileId;
                IReadOnlyList<TileId> tileIds = opt.TileIds;

                if (string.Equals(cap, CapabilityTileMark, StringComparison.Ordinal))
                {
                    optFeat[row + 1] = 1.0f;
                }
                else if (string.Equals(cap, CapabilitySleeveBloom, StringComparison.Ordinal))
                {
                    if (!isOptOffer)
                    {
                        optFeat[row + 2] = 1.0f;
                    }
                    else if (safeDef || string.Equals(optId, OptionSleeveFirst, StringComparison.Ordinal))
                    {
                        optFeat[row + 3] = 1.0f;
                    }
                    else if (string.Equals(optId, OptionSleeveThird, StringComparison.Ordinal))
                    {
                        optFeat[row + 5] = 1.0f;
                    }
                    else
                    {
                        optFeat[row + 4] = 1.0f;
                    }
                }
                else if (string.Equals(cap, CapabilityBeamSwap, StringComparison.Ordinal))
                {
                    if (!isOptOffer)
                    {
                        optFeat[row + 6] = 1.0f;
                    }
                    else if (safeDef || string.Equals(optId, OptionBeamKeep, StringComparison.Ordinal))
                    {
                        optFeat[row + 7] = 1.0f;
                    }
                    else if (targetSlot.HasValue && targetSlot.Value.Kind == AiBeamSwapSlotKind.WallSlot)
                    {
                        optFeat[row + 8] = 1.0f;
                    }
                    else
                    {
                        optFeat[row + 9] = 1.0f;
                    }
                }

                optFeat[row + 10] = Clamp(cost / 10.0f, 0.0f, 4.0f);
                optFeat[row + 11] = safeDef ? 1.0f : 0.0f;
                optFeat[row + 12] = isOptOffer ? 1.0f : 0.0f;
                optFeat[row + 13] = affordable ? 1.0f : 0.0f;

                if (tileIds.Count > 0)
                {
                    if (string.Equals(cap, CapabilityTileMark, StringComparison.Ordinal))
                    {
                        float sumType = 0.0f;
                        float sumVal = 0.0f;
                        int redC = 0;
                        int sumDora = 0;
                        for (int i = 0; i < tileIds.Count; i++)
                        {
                            TileId tile = tileIds[i];
                            sumType += (tile.TypeIndex + 1) / 34.0f;
                            if (tile.IsRedFive)
                            {
                                redC++;
                            }

                            sumVal += handSpan.Length > 0 ? AiCheatHeuristics.TileValue(tile, handSpan) : 0;
                            sumDora += doraHits[tile.TypeIndex];
                        }

                        optFeat[row + 14] = CanonicalZero(sumType / tileIds.Count);
                        optFeat[row + 15] = Clamp(redC / 3.0f, 0.0f, 1.0f);
                        optFeat[row + 16] = Clamp(tileIds.Count / 4.0f, 0.0f, 1.0f);
                        float mv = sumVal / tileIds.Count;
                        optFeat[row + 17] = Clamp(mv / 40.0f, -1.0f, 2.0f);
                        optFeat[row + 18] = Clamp(sumDora / 4.0f, 0.0f, 1.0f);
                        optFeat[row + 26] = Clamp(mv / 40.0f, -2.0f, 2.0f);
                    }
                    else
                    {
                        TileId tile = tileIds[0];
                        optFeat[row + 14] = (tile.TypeIndex + 1) / 34.0f;
                        optFeat[row + 15] = tile.IsRedFive ? 1.0f : 0.0f;
                        optFeat[row + 16] = Clamp(tileIds.Count / 4.0f, 0.0f, 1.0f);
                        float tv = handSpan.Length > 0 ? AiCheatHeuristics.TileValue(tile, handSpan) : 0;
                        optFeat[row + 17] = Clamp(tv / 40.0f, -1.0f, 2.0f);
                        optFeat[row + 18] = Clamp(doraHits[tile.TypeIndex] / 4.0f, 0.0f, 1.0f);
                    }
                }

                if (targetSlot.HasValue)
                {
                    optFeat[row + 19] = 1.0f;
                    optFeat[row + 20] = Clamp(targetSlot.Value.Index / 122.0f, 0.0f, 1.0f);
                    if (targetMarked && targetTile.HasValue)
                    {
                        TileId target = targetTile.Value;
                        optFeat[row + 21] = 1.0f;
                        optFeat[row + 22] = 0.0f;
                        optFeat[row + 23] = (target.TypeIndex + 1) / 34.0f;
                        optFeat[row + 24] = target.IsRedFive ? 1.0f : 0.0f;
                    }
                    else
                    {
                        optFeat[row + 21] = 0.0f;
                        optFeat[row + 22] = 1.0f;
                    }
                }

                if (string.Equals(cap, CapabilityTileMark, StringComparison.Ordinal))
                {
                    optFeat[row + 27] = Clamp(0.09f + (0.045f * markGroupCount), 0.0f, 1.0f);
                }
                else if (string.Equals(cap, CapabilitySleeveBloom, StringComparison.Ordinal))
                {
                    if (!isOptOffer)
                    {
                        if (tileIds.Count > 0 && handSpan.Length > 0)
                        {
                            optFeat[row + 26] = Clamp(
                                -AiCheatHeuristics.TileValue(tileIds[0], handSpan) / 40.0f,
                                -2.0f,
                                2.0f);
                        }

                        optFeat[row + 27] = opportunity.SleeveDrawKind == AiSleeveBloomDrawKind.Rinshan
                            ? 0.25f
                            : 0.21f;
                    }
                    else if (!safeDef && !string.Equals(optId, OptionSleeveFirst, StringComparison.Ordinal))
                    {
                        if (tileIds.Count > 0 && handSpan.Length > 0 && sleeveFirst.HasValue)
                        {
                            TileId cand = tileIds[0];
                            TileId first = sleeveFirst.Value;
                            int newLen = ReplaceOnce(handSpan, first, cand, replacedHand);
                            ReadOnlySpan<TileId> candHand = replacedHand.Slice(0, newLen);
                            int shAfter = AiShantenCalculator.CalculateBestPostDiscardShanten(candHand);
                            optFeat[row + 25] = Clamp((shBefore - shAfter) / 4.0f, -1.0f, 1.0f);
                            optFeat[row + 26] = Clamp(
                                (AiCheatHeuristics.TileValue(cand, candHand) -
                                 AiCheatHeuristics.TileValue(first, handSpan)) / 40.0f,
                                -2.0f,
                                2.0f);
                        }

                        optFeat[row + 27] = string.Equals(optId, OptionSleeveThird, StringComparison.Ordinal)
                            ? 0.30f
                            : 0.225f;
                    }
                }
                else if (string.Equals(cap, CapabilityBeamSwap, StringComparison.Ordinal))
                {
                    if (!isOptOffer)
                    {
                        optFeat[row + 27] = 0.325f;
                    }
                    else if (!safeDef && !string.Equals(optId, OptionBeamKeep, StringComparison.Ordinal))
                    {
                        optFeat[row + 27] =
                            (targetSlot.HasValue && targetSlot.Value.Kind == AiBeamSwapSlotKind.WallSlot)
                                ? 0.275f
                                : 0.325f;
                        if (tileIds.Count > 0 && handSpan.Length > 0)
                        {
                            TileId give = tileIds[0];
                            float giveVal = AiCheatHeuristics.TileValue(give, handSpan);
                            if (targetMarked && targetTile.HasValue)
                            {
                                TileId take = targetTile.Value;
                                int newLen = ReplaceOnce(handSpan, give, take, replacedHand);
                                ReadOnlySpan<TileId> newHand = replacedHand.Slice(0, newLen);
                                int shAfter = AiShantenCalculator.CalculateBestPostDiscardShanten(newHand);
                                optFeat[row + 25] = Clamp((shBefore - shAfter) / 4.0f, -1.0f, 1.0f);
                                optFeat[row + 26] = Clamp(
                                    (AiCheatHeuristics.TileValue(take, newHand) - giveVal) / 40.0f,
                                    -2.0f,
                                    2.0f);
                            }
                            else
                            {
                                optFeat[row + 26] = Clamp(-giveVal / 40.0f, -2.0f, 2.0f);
                            }
                        }
                    }
                }
            }

            return activeCount;
        }

        private static int ReplaceOnce(
            ReadOnlySpan<TileId> source,
            TileId oldTile,
            TileId newTile,
            Span<TileId> dest)
        {
            int written = 0;
            bool removed = false;
            for (int i = 0; i < source.Length; i++)
            {
                TileId t = source[i];
                if (!removed && t == oldTile)
                {
                    removed = true;
                    continue;
                }

                dest[written++] = t;
            }

            dest[written++] = newTile;
            return written;
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        private static int RelSeat(int absSeat, int viewerSeat) => (absSeat - viewerSeat + 4) & 3;

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        private static int SuitGroup(int typeIndex) =>
            typeIndex < 9 ? 0 : typeIndex < 18 ? 1 : typeIndex < 27 ? 2 : typeIndex < 31 ? 3 : 4;

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        private static void Broadcast(Span<float> board, int channel, float value)
        {
            float canonical = CanonicalZero(value);
            if (canonical == 0.0f)
            {
                return;
            }

            int offset = channel * TileTypes;
            for (int t = 0; t < TileTypes; t++)
            {
                board[offset + t] = canonical;
            }
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        private static float Clamp(float value, float min, float max)
        {
            float clamped = value < min ? min : (value > max ? max : value);
            return clamped == 0.0f ? 0.0f : clamped;
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        private static float CanonicalZero(float value) => value == 0.0f ? 0.0f : value;
    }
}
