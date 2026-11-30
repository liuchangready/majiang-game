using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using Mahjong.Domain;
using Mahjong.Domain.Cheat;

namespace Mahjong.Ai
{
    /// <summary>
    /// Frozen tensor contract version header matching <c>tests/ai-tensor-contract-v1/manifest.v1.json</c>.
    /// Used by <see cref="AiFeatureEncoder"/> to fail closed on incompatible model/manifest versions.
    /// </summary>
    public readonly struct AiTensorContractVersion : IEquatable<AiTensorContractVersion>
    {
        public static AiTensorContractVersion Current { get; } = new AiTensorContractVersion(
            AiFeatureEncoder.SchemaVersion,
            AiFeatureEncoder.LayoutVersion,
            AiFeatureEncoder.FeatureVersion,
            AiFeatureEncoder.CapabilityContractVersion);

        public AiTensorContractVersion(
            string schemaVersion,
            int layoutVersion,
            int featureVersion,
            int capabilityContractVersion)
        {
            SchemaVersion = AiGuard.RequireText(schemaVersion, nameof(schemaVersion));
            LayoutVersion = layoutVersion;
            FeatureVersion = featureVersion;
            CapabilityContractVersion = capabilityContractVersion;
        }

        public string SchemaVersion { get; }

        public int LayoutVersion { get; }

        public int FeatureVersion { get; }

        public int CapabilityContractVersion { get; }

        public bool Equals(AiTensorContractVersion other)
        {
            return string.Equals(SchemaVersion, other.SchemaVersion, StringComparison.Ordinal) &&
                   LayoutVersion == other.LayoutVersion &&
                   FeatureVersion == other.FeatureVersion &&
                   CapabilityContractVersion == other.CapabilityContractVersion;
        }

        public override bool Equals(object? obj) => obj is AiTensorContractVersion other && Equals(other);

        public override int GetHashCode()
        {
            unchecked
            {
                int hash = StringComparer.Ordinal.GetHashCode(SchemaVersion ?? string.Empty);
                hash = (hash * 397) ^ LayoutVersion;
                hash = (hash * 397) ^ FeatureVersion;
                hash = (hash * 397) ^ CapabilityContractVersion;
                return hash;
            }
        }

        public static bool operator ==(AiTensorContractVersion left, AiTensorContractVersion right) => left.Equals(right);

        public static bool operator !=(AiTensorContractVersion left, AiTensorContractVersion right) => !left.Equals(right);
    }

    /// <summary>
    /// Accompanying read-only table facts captured atomically alongside <see cref="AiObservation"/>
    /// or <see cref="AiCheatOpportunity"/> (M2-02 wiring for contract §6 G-01..G-06).
    /// Contains strictly public table state, own-seat furiten, and own-seat authorized tile marks;
    /// never opponent closed tiles, opponent furiten, opponent closed-kan tile identities, wall order,
    /// deadlines, request IDs, epochs, or RNG seeds.
    /// </summary>
    public sealed class AiEncodingTableContext
    {
        private static readonly ReadOnlyCollection<bool> DefaultFourFalse =
            new ReadOnlyCollection<bool>(new[] { false, false, false, false });

        private static readonly ReadOnlyCollection<int> DefaultFourZeros =
            new ReadOnlyCollection<int>(new[] { 0, 0, 0, 0 });

        private static readonly ReadOnlyCollection<bool> EmptyBools =
            new ReadOnlyCollection<bool>(Array.Empty<bool>());

        private static readonly ReadOnlyCollection<AiTileMarkGroupFacts> EmptyGroups =
            new ReadOnlyCollection<AiTileMarkGroupFacts>(Array.Empty<AiTileMarkGroupFacts>());

        public AiEncodingTableContext(
            IReadOnlyList<bool>? discardTsumogiriFlags = null,
            IReadOnlyList<bool>? seatRiichi = null,
            IReadOnlyList<int>? concealedKanCounts = null,
            bool selfFuriten = false,
            IReadOnlyList<AiTileMarkGroupFacts>? activeTileMarkGroups = null,
            int roundNumber = 0,
            int honbaSticks = 0,
            int riichiSticks = 0,
            RoundPhase phase = RoundPhase.Discard,
            TileId? lastDiscard = null,
            string? characterId = null,
            int characterTraitsVersion = PlayerCharacterIds.CurrentTraitsVersion,
            bool isTakeoverSeat = false)
        {
            if (roundNumber < 0 || roundNumber > 3)
            {
                throw new ArgumentOutOfRangeException(nameof(roundNumber), roundNumber, "Round number must be 0..3.");
            }

            if (honbaSticks < 0)
            {
                throw new ArgumentOutOfRangeException(nameof(honbaSticks), honbaSticks, "Honba sticks cannot be negative.");
            }

            if (riichiSticks < 0)
            {
                throw new ArgumentOutOfRangeException(nameof(riichiSticks), riichiSticks, "Riichi sticks cannot be negative.");
            }

            if (phase < RoundPhase.Stacking || phase > RoundPhase.RoundEnd)
            {
                throw new ArgumentOutOfRangeException(nameof(phase), phase, "Unknown round phase.");
            }

            if (characterTraitsVersion < 1)
            {
                throw new ArgumentOutOfRangeException(
                    nameof(characterTraitsVersion),
                    characterTraitsVersion,
                    "Character traits version must be positive.");
            }

            DiscardTsumogiriFlags = CopyBools(discardTsumogiriFlags);
            SeatRiichi = CopySeatFlags(seatRiichi);
            ConcealedKanCounts = CopyConcealedKanCounts(concealedKanCounts);
            SelfFuriten = selfFuriten;
            ActiveTileMarkGroups = CopyMarkGroups(activeTileMarkGroups);
            RoundNumber = roundNumber;
            HonbaSticks = honbaSticks;
            RiichiSticks = riichiSticks;
            Phase = phase;
            LastDiscard = lastDiscard;
            CharacterId = string.IsNullOrWhiteSpace(characterId) ? PlayerCharacterIds.Player : characterId!;
            CharacterTraitsVersion = characterTraitsVersion;
            IsTakeoverSeat = isTakeoverSeat;
        }

        public IReadOnlyList<bool> DiscardTsumogiriFlags { get; }

        public IReadOnlyList<bool> SeatRiichi { get; }

        public IReadOnlyList<int> ConcealedKanCounts { get; }

        public bool SelfFuriten { get; }

        public IReadOnlyList<AiTileMarkGroupFacts> ActiveTileMarkGroups { get; }

        public int RoundNumber { get; }

        public int HonbaSticks { get; }

        public int RiichiSticks { get; }

        public RoundPhase Phase { get; }

        public TileId? LastDiscard { get; }

        public string CharacterId { get; }

        public int CharacterTraitsVersion { get; }

        public bool IsTakeoverSeat { get; }

        private static ReadOnlyCollection<bool> CopyBools(IReadOnlyList<bool>? source)
        {
            if (source == null || source.Count == 0)
            {
                return EmptyBools;
            }

            var copy = new bool[source.Count];
            for (int i = 0; i < source.Count; i++)
            {
                copy[i] = source[i];
            }

            return new ReadOnlyCollection<bool>(copy);
        }

        private static ReadOnlyCollection<bool> CopySeatFlags(IReadOnlyList<bool>? source)
        {
            if (source == null)
            {
                return DefaultFourFalse;
            }

            if (source.Count != 4)
            {
                throw new ArgumentException("SeatRiichi must contain exactly 4 seat flags.", nameof(source));
            }

            var copy = new bool[4];
            for (int i = 0; i < 4; i++)
            {
                copy[i] = source[i];
            }

            return new ReadOnlyCollection<bool>(copy);
        }

        private static ReadOnlyCollection<int> CopyConcealedKanCounts(IReadOnlyList<int>? source)
        {
            if (source == null)
            {
                return DefaultFourZeros;
            }

            if (source.Count != 4)
            {
                throw new ArgumentException("ConcealedKanCounts must contain exactly 4 seat counts.", nameof(source));
            }

            var copy = new int[4];
            for (int i = 0; i < 4; i++)
            {
                int count = source[i];
                if (count < 0 || count > 4)
                {
                    throw new ArgumentOutOfRangeException(
                        nameof(source),
                        count,
                        "ConcealedKanCounts per seat must be in 0..4.");
                }

                copy[i] = count;
            }

            return new ReadOnlyCollection<int>(copy);
        }

        private static ReadOnlyCollection<AiTileMarkGroupFacts> CopyMarkGroups(IReadOnlyList<AiTileMarkGroupFacts>? source)
        {
            if (source == null || source.Count == 0)
            {
                return EmptyGroups;
            }

            var copy = new AiTileMarkGroupFacts[source.Count];
            for (int i = 0; i < source.Count; i++)
            {
                AiTileMarkGroupFacts group = source[i] ??
                    throw new ArgumentException("ActiveTileMarkGroups cannot contain null.", nameof(source));
                copy[i] = group.DeepCopy();
            }

            return new ReadOnlyCollection<AiTileMarkGroupFacts>(copy);
        }
    }

    /// <summary>
    /// Caller-supplied <see cref="Span{T}"/> destinations for zero-allocation encoding of the
    /// seven frozen v1 input tensors (total 5,694 floats = 22,776 bytes).
    /// </summary>
    public readonly ref struct AiEncodedInputSpans
    {
        public AiEncodedInputSpans(
            Span<float> boardFeatures,
            Span<float> legalActionFeatures,
            Span<float> legalActionMask,
            Span<float> cheatContext,
            Span<float> characterStyle,
            Span<float> cheatOptionFeatures,
            Span<float> cheatOptionMask)
        {
            RequireLength(boardFeatures, AiFeatureEncoder.BoardLength, nameof(boardFeatures));
            RequireLength(legalActionFeatures, AiFeatureEncoder.LegalActionFeaturesLength, nameof(legalActionFeatures));
            RequireLength(legalActionMask, AiFeatureEncoder.LegalActionMaskLength, nameof(legalActionMask));
            RequireLength(cheatContext, AiFeatureEncoder.CheatContextDim, nameof(cheatContext));
            RequireLength(characterStyle, AiFeatureEncoder.StyleDim, nameof(characterStyle));
            RequireLength(cheatOptionFeatures, AiFeatureEncoder.CheatOptionFeaturesLength, nameof(cheatOptionFeatures));
            RequireLength(cheatOptionMask, AiFeatureEncoder.CheatOptionMaskLength, nameof(cheatOptionMask));

            BoardFeatures = boardFeatures;
            LegalActionFeatures = legalActionFeatures;
            LegalActionMask = legalActionMask;
            CheatContext = cheatContext;
            CharacterStyle = characterStyle;
            CheatOptionFeatures = cheatOptionFeatures;
            CheatOptionMask = cheatOptionMask;
        }

        public Span<float> BoardFeatures { get; }

        public Span<float> LegalActionFeatures { get; }

        public Span<float> LegalActionMask { get; }

        public Span<float> CheatContext { get; }

        public Span<float> CharacterStyle { get; }

        public Span<float> CheatOptionFeatures { get; }

        public Span<float> CheatOptionMask { get; }

        public void Clear()
        {
            BoardFeatures.Clear();
            LegalActionFeatures.Clear();
            LegalActionMask.Clear();
            CheatContext.Clear();
            CharacterStyle.Clear();
            CheatOptionFeatures.Clear();
            CheatOptionMask.Clear();
        }

        private static void RequireLength(Span<float> span, int expectedLength, string name)
        {
            if (span.Length != expectedLength)
            {
                throw new ArgumentException(
                    name + " must have length " + expectedLength + ", actual " + span.Length + ".",
                    name);
            }
        }
    }

    /// <summary>
    /// Pre-allocated single-sample input and output tensor arrays suitable for pooled
    /// steady-state zero-allocation encoding and inference (M2-02 / M2-03).
    /// </summary>
    public sealed class AiEncodedBuffers
    {
        public float[] BoardFeatures { get; } = new float[AiFeatureEncoder.BoardLength];

        public float[] LegalActionFeatures { get; } = new float[AiFeatureEncoder.LegalActionFeaturesLength];

        public float[] LegalActionMask { get; } = new float[AiFeatureEncoder.LegalActionMaskLength];

        public float[] CheatContext { get; } = new float[AiFeatureEncoder.CheatContextDim];

        public float[] CharacterStyle { get; } = new float[AiFeatureEncoder.StyleDim];

        public float[] CheatOptionFeatures { get; } = new float[AiFeatureEncoder.CheatOptionFeaturesLength];

        public float[] CheatOptionMask { get; } = new float[AiFeatureEncoder.CheatOptionMaskLength];

        public float[] OrdinaryLogits { get; } = new float[AiFeatureEncoder.OrdinaryMaxActions];

        public float[] CheatLogits { get; } = new float[AiFeatureEncoder.CheatTotalSlots];

        public float[] Value { get; } = new float[1];

        public AiEncodedInputSpans AsInputSpans()
        {
            return new AiEncodedInputSpans(
                BoardFeatures,
                LegalActionFeatures,
                LegalActionMask,
                CheatContext,
                CharacterStyle,
                CheatOptionFeatures,
                CheatOptionMask);
        }

        public void ClearInputs()
        {
            Array.Clear(BoardFeatures, 0, BoardFeatures.Length);
            Array.Clear(LegalActionFeatures, 0, LegalActionFeatures.Length);
            Array.Clear(LegalActionMask, 0, LegalActionMask.Length);
            Array.Clear(CheatContext, 0, CheatContext.Length);
            Array.Clear(CharacterStyle, 0, CharacterStyle.Length);
            Array.Clear(CheatOptionFeatures, 0, CheatOptionFeatures.Length);
            Array.Clear(CheatOptionMask, 0, CheatOptionMask.Length);
        }

        public void ClearOutputs()
        {
            Array.Clear(OrdinaryLogits, 0, OrdinaryLogits.Length);
            Array.Clear(CheatLogits, 0, CheatLogits.Length);
            Array.Clear(Value, 0, Value.Length);
        }
    }

    public enum AiEncodingWindowKind : byte
    {
        Ordinary = 0,
        CheatOptionalActivation = 1,
        CheatPaidOffer = 2
    }

    public enum AiEncodingFallbackKind : byte
    {
        None = 0,
        OrdinaryWholeWindowHeuristic = 1,
        CheatOptionalSlot0Skip = 2,
        CheatPaidOfferSafeDefault = 3
    }

    /// <summary>
    /// Zero-allocation result returned by <see cref="AiFeatureEncoder"/> indicating whether the
    /// encoded buffers are valid for model forward execution or require immediate staged fallback.
    /// </summary>
    public readonly struct AiFeatureEncodingResult
    {
        internal AiFeatureEncodingResult(
            bool isSuccess,
            AiEncodingWindowKind windowKind,
            AiEncodingFallbackKind fallbackKind,
            string reasonCode,
            int activeCandidateCount,
            string? safeDefaultOptionId)
        {
            IsSuccess = isSuccess;
            WindowKind = windowKind;
            FallbackKind = fallbackKind;
            ReasonCode = reasonCode;
            ActiveCandidateCount = activeCandidateCount;
            SafeDefaultOptionId = safeDefaultOptionId;
        }

        public bool IsSuccess { get; }

        public bool SkipModelInference => !IsSuccess;

        public AiEncodingWindowKind WindowKind { get; }

        public AiEncodingFallbackKind FallbackKind { get; }

        public string ReasonCode { get; }

        public int ActiveCandidateCount { get; }

        public string? SafeDefaultOptionId { get; }

        internal static AiFeatureEncodingResult Success(
            AiEncodingWindowKind windowKind,
            int activeCandidateCount,
            string? safeDefaultOptionId = null)
        {
            return new AiFeatureEncodingResult(
                isSuccess: true,
                windowKind: windowKind,
                fallbackKind: AiEncodingFallbackKind.None,
                reasonCode: string.Empty,
                activeCandidateCount: activeCandidateCount,
                safeDefaultOptionId: safeDefaultOptionId);
        }

        internal static AiFeatureEncodingResult Fallback(
            AiEncodingWindowKind windowKind,
            AiEncodingFallbackKind fallbackKind,
            string reasonCode,
            string? safeDefaultOptionId = null)
        {
            return new AiFeatureEncodingResult(
                isSuccess: false,
                windowKind: windowKind,
                fallbackKind: fallbackKind,
                reasonCode: reasonCode,
                activeCandidateCount: 0,
                safeDefaultOptionId: safeDefaultOptionId);
        }
    }
}
