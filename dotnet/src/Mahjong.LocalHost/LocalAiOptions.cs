using System;
using System.Collections.Generic;
using Mahjong.Ai;

namespace Mahjong.LocalHost
{
    /// <summary>Stable AI profile ids understood by the local table driver.</summary>
    public static class LocalAiProfiles
    {
        /// <summary>The historical local driver heuristic. Kept as the default for compatibility.</summary>
        public const string LegacyHeuristic = AiProfileIds.LegacyHeuristic;

        /// <summary>Ordinary actions only, delegated to <c>BasicAiStrategy</c>.</summary>
        public const string Basic = AiProfileIds.Basic;

        /// <summary>
        /// Ordinary actions delegated to <c>BasicAiStrategy</c>, with seeded random selection
        /// among the authority's authorized cheat candidates.
        /// </summary>
        public const string RandomCheatBasic = AiProfileIds.RandomCheatBasic;

        /// <summary>
        /// Ordinary actions delegated to <c>BasicAiStrategy</c>, with deterministic staged
        /// scoring over authorized cheat candidates using visible hand/table facts.
        /// </summary>
        public const string ScoredCheatBasic = AiProfileIds.ScoredCheatBasic;

        /// <summary>
        /// Model-backed policy scheduled asynchronously outside the actor via <see cref="IModelInferenceSession"/>,
        /// with monotonic soft-budgeting and staged fallbacks.
        /// </summary>
        public const string ModelInference = AiProfileIds.ModelInference;

        public static bool IsKnown(string? profileId) => AiProfileIds.IsBuiltIn(profileId);
    }

    /// <summary>
    /// Local AI configuration. Supports both legacy single-profile configuration and
    /// M1-04 per-seat <see cref="CharacterAiProfile"/> assembly (<see cref="SeatProfiles"/>)
    /// plus an optional <see cref="TakeoverProfile"/>. Cheat legality, cost and
    /// authorization stay with the Domain authority.
    /// </summary>
    public sealed class LocalAiOptions
    {
        public string ProfileId { get; set; } = LocalAiProfiles.LegacyHeuristic;

        /// <summary>Explicit base seed for isolated per-seat random streams (SplitMix64).</summary>
        public ulong Seed { get; set; } = 1UL;

        /// <summary>When false the single-profile cheat strategies behave like Basic (no paid cheat chosen).</summary>
        public bool AllowCheats { get; set; }

        /// <summary>Strategy-level per-round cheat budget for single-profile mode.</summary>
        public int MaxSpendPerRound { get; set; } = 60;

        /// <summary>Points the strategy must keep unspent in single-profile mode.</summary>
        public int ReservePoints { get; set; }

        /// <summary>
        /// Whether a disconnected human's takeover seat may initiate new paid cheats.
        /// Defaults to false, matching AiCheatPolicy and the AI design's takeover rule.
        /// </summary>
        public bool TakeoverMaySpend { get; set; }

        /// <summary>
        /// Optional four-seat profile assembly (seats 0..3). When null, all seats inherit
        /// the single-profile properties above with isolated per-seat strategy and RNG state.
        /// </summary>
        public IReadOnlyList<CharacterAiProfile>? SeatProfiles { get; set; }

        /// <summary>
        /// Optional explicit takeover profile applied when a human seat enters Takeover.
        /// When null, takeover defaults to a dedicated non-spending Basic profile unless
        /// <see cref="TakeoverMaySpend"/> (or seat policy) explicitly opts in.
        /// </summary>
        public CharacterAiProfile? TakeoverProfile { get; set; }

        /// <summary>
        /// Fallback strategy id used when a seat profile's strategy id or model version is
        /// missing or incompatible (<c>baseline-basic</c> or <c>legacy-heuristic</c>).
        /// </summary>
        public string FallbackProfileId { get; set; } = LocalAiProfiles.Basic;

        /// <summary>
        /// Optional pure-managed model inference session injected by the host/composition root.
        /// </summary>
        public IModelInferenceSession? ModelSession { get; set; }

        /// <summary>
        /// Optional expected model version tag applied when <see cref="SeatProfiles"/> is null
        /// and <see cref="ProfileId"/> is <see cref="LocalAiProfiles.ModelInference"/>.
        /// </summary>
        public string? ModelVersion { get; set; }

        /// <summary>
        /// Optional explicit degradation reason recorded by the composition root when
        /// <see cref="ModelSession"/> could not be loaded (e.g. missing, manifest/hash/version mismatch).
        /// </summary>
        public string? DegradedFallbackReason { get; set; }

        /// <summary>
        /// Optional configuration for the bounded asynchronous inference scheduler.
        /// </summary>
        public AiInferenceSchedulerOptions? InferenceScheduler { get; set; }

        internal void Validate()
        {
            if (MaxSpendPerRound < 0 || ReservePoints < 0)
            {
                throw new LocalTableException(
                    LocalTableErrorKind.InvalidOptions,
                    "AI cheat budget and reserve must be non-negative.");
            }

            InferenceScheduler?.Validate();

            if (SeatProfiles != null)
            {
                if (SeatProfiles.Count != 4)
                {
                    throw new LocalTableException(
                        LocalTableErrorKind.InvalidOptions,
                        "SeatProfiles must contain exactly 4 seats.");
                }

                for (int seat = 0; seat < 4; seat++)
                {
                    if (SeatProfiles[seat] == null)
                    {
                        throw new LocalTableException(
                            LocalTableErrorKind.InvalidOptions,
                            "SeatProfiles[" + seat + "] must not be null.");
                    }
                }
            }
        }

        public CharacterAiProfile[] ResolveSeatProfiles()
        {
            if (SeatProfiles != null)
            {
                var resolved = new CharacterAiProfile[4];
                for (int seat = 0; seat < 4; seat++)
                {
                    resolved[seat] = SeatProfiles[seat];
                }

                return resolved;
            }

            var singlePolicy = new AiCheatPolicy(
                enabled: AllowCheats,
                maxSpendPerRound: MaxSpendPerRound,
                reservePoints: ReservePoints,
                takeoverMaySpend: TakeoverMaySpend);
            string fallback = ResolveFallbackProfileId();
            var seats = new CharacterAiProfile[4];
            for (int seat = 0; seat < 4; seat++)
            {
                ulong seatSeed = DeriveSeatSeed(Seed, seat);
                string profileId = string.IsNullOrWhiteSpace(ProfileId) ? string.Empty : ProfileId;
                bool isModelProfile = string.Equals(profileId, LocalAiProfiles.ModelInference, StringComparison.Ordinal);
                seats[seat] = new CharacterAiProfile(
                    string.IsNullOrWhiteSpace(profileId) ? "missing-profile" : profileId,
                    profileId,
                    CharacterStyle.Neutral,
                    singlePolicy,
                    modelVersion: isModelProfile ? ModelVersion : null,
                    fallbackStrategyId: isModelProfile ? fallback : null,
                    seed: seatSeed);
            }

            return seats;
        }

        internal string ResolveFallbackProfileId()
        {
            if (string.Equals(FallbackProfileId, LocalAiProfiles.LegacyHeuristic, StringComparison.Ordinal))
            {
                return LocalAiProfiles.LegacyHeuristic;
            }

            return LocalAiProfiles.Basic;
        }

        internal LocalAiOptions Clone()
        {
            CharacterAiProfile[]? clonedSeats = null;
            if (SeatProfiles != null)
            {
                clonedSeats = new CharacterAiProfile[SeatProfiles.Count];
                for (int i = 0; i < SeatProfiles.Count; i++)
                {
                    clonedSeats[i] = SeatProfiles[i];
                }
            }

            return new LocalAiOptions
            {
                ProfileId = ProfileId,
                Seed = Seed,
                AllowCheats = AllowCheats,
                MaxSpendPerRound = MaxSpendPerRound,
                ReservePoints = ReservePoints,
                TakeoverMaySpend = TakeoverMaySpend,
                SeatProfiles = clonedSeats,
                TakeoverProfile = TakeoverProfile,
                FallbackProfileId = FallbackProfileId,
                ModelSession = ModelSession,
                ModelVersion = ModelVersion,
                DegradedFallbackReason = DegradedFallbackReason,
                InferenceScheduler = InferenceScheduler?.Clone()
            };
        }

        internal static ulong DeriveSeatSeed(ulong baseSeed, int seat)
        {
            ulong z = baseSeed + (0x9E3779B97F4A7C15UL * (ulong)(seat + 1));
            z = (z ^ (z >> 30)) * 0xBF58476D1CE4E5B9UL;
            z = (z ^ (z >> 27)) * 0x94D049BB133111EBUL;
            return z ^ (z >> 31);
        }
    }

    /// <summary>One sanitized AI decision observation for validation evidence.</summary>
    public sealed class LocalAiDecisionRecord
    {
        public LocalAiDecisionRecord(
            string roundId,
            int seat,
            string phase,
            string decisionKind,
            string optionId,
            string capabilityId,
            string status,
            string reasonCode,
            string detail,
            long stateVersion)
            : this(
                roundId,
                seat,
                phase,
                decisionKind,
                optionId,
                capabilityId,
                status,
                reasonCode,
                detail,
                stateVersion,
                string.Empty,
                string.Empty)
        {
        }

        public LocalAiDecisionRecord(
            string roundId,
            int seat,
            string phase,
            string decisionKind,
            string optionId,
            string capabilityId,
            string status,
            string reasonCode,
            string detail,
            long stateVersion,
            string profileId,
            string strategyId)
            : this(
                roundId,
                seat,
                phase,
                decisionKind,
                optionId,
                capabilityId,
                status,
                reasonCode,
                detail,
                stateVersion,
                profileId,
                strategyId,
                controlEpoch: 0L,
                recoveryGeneration: 0L,
                decisionId: string.Empty,
                requestId: string.Empty,
                offerId: string.Empty,
                windowId: string.Empty,
                isOfferChoice: false,
                hasThirdCandidate: false,
                safeDefaultOptionId: string.Empty,
                legalOptionCount: 0,
                legalCapabilities: string.Empty,
                cheatPointsBefore: null,
                spentThisRoundBefore: null,
                optionCost: null,
                authoritativeStateVersionAfter: null,
                eventSeq: null,
                receiptStatus: string.Empty,
                replayed: false,
                isDefaultResolution: false)
        {
        }

        public LocalAiDecisionRecord(
            string roundId,
            int seat,
            string phase,
            string decisionKind,
            string optionId,
            string capabilityId,
            string status,
            string reasonCode,
            string detail,
            long stateVersion,
            string profileId,
            string strategyId,
            long controlEpoch,
            long recoveryGeneration,
            string decisionId,
            string requestId,
            string offerId,
            string windowId,
            bool isOfferChoice,
            bool hasThirdCandidate,
            string safeDefaultOptionId,
            int legalOptionCount,
            string legalCapabilities,
            int? cheatPointsBefore,
            int? spentThisRoundBefore,
            int? optionCost,
            long? authoritativeStateVersionAfter,
            long? eventSeq,
            string receiptStatus,
            bool replayed,
            bool isDefaultResolution)
        {
            RoundId = roundId ?? string.Empty;
            Seat = seat;
            Phase = phase ?? string.Empty;
            DecisionKind = decisionKind ?? string.Empty;
            OptionId = optionId ?? string.Empty;
            CapabilityId = capabilityId ?? string.Empty;
            Status = status ?? string.Empty;
            ReasonCode = reasonCode ?? string.Empty;
            Detail = detail ?? string.Empty;
            StateVersion = stateVersion;
            ProfileId = profileId ?? string.Empty;
            StrategyId = strategyId ?? string.Empty;
            ControlEpoch = controlEpoch;
            RecoveryGeneration = recoveryGeneration;
            DecisionId = decisionId ?? string.Empty;
            RequestId = requestId ?? string.Empty;
            OfferId = offerId ?? string.Empty;
            WindowId = windowId ?? string.Empty;
            IsOfferChoice = isOfferChoice;
            HasThirdCandidate = hasThirdCandidate;
            SafeDefaultOptionId = safeDefaultOptionId ?? string.Empty;
            LegalOptionCount = legalOptionCount;
            LegalCapabilities = legalCapabilities ?? string.Empty;
            CheatPointsBefore = cheatPointsBefore;
            SpentThisRoundBefore = spentThisRoundBefore;
            OptionCost = optionCost;
            AuthoritativeStateVersionAfter = authoritativeStateVersionAfter;
            EventSeq = eventSeq;
            ReceiptStatus = receiptStatus ?? string.Empty;
            Replayed = replayed;
            IsDefaultResolution = isDefaultResolution;
        }

        public string RoundId { get; }

        public int Seat { get; }

        public string Phase { get; }

        /// <summary><c>ordinary</c>, <c>cheat</c>, <c>cheat-skip</c>, <c>cheat-fallback</c>, <c>timeout-default</c> or <c>strategy-fallback</c>.</summary>
        public string DecisionKind { get; }

        public string OptionId { get; }

        /// <summary><c>mahjong</c> or a stable cheat capability id.</summary>
        public string CapabilityId { get; }

        public string Status { get; }

        public string ReasonCode { get; }

        public string Detail { get; }

        public long StateVersion { get; }

        public string ProfileId { get; }

        public string StrategyId { get; }

        public long ControlEpoch { get; }

        public long RecoveryGeneration { get; }

        public string DecisionId { get; }

        public string RequestId { get; }

        public string OfferId { get; }

        public string WindowId { get; }

        public bool IsOfferChoice { get; }

        public bool HasThirdCandidate { get; }

        public string SafeDefaultOptionId { get; }

        public int LegalOptionCount { get; }

        public string LegalCapabilities { get; }

        public int? CheatPointsBefore { get; }

        public int? SpentThisRoundBefore { get; }

        public int? OptionCost { get; }

        public long? AuthoritativeStateVersionAfter { get; }

        public long? EventSeq { get; }

        public string ReceiptStatus { get; }

        public bool Replayed { get; }

        public bool IsDefaultResolution { get; }
    }

    /// <summary>Receives sanitized decision records; never hidden hands, wall order or seeds.</summary>
    public interface ILocalAiDecisionObserver
    {
        void OnDecision(LocalAiDecisionRecord record);
    }

    /// <summary>
    /// Sanitized per-window latency breakdown emitted by <see cref="LocalTableDriver"/> for
    /// steady-state Local Lite L1 measurement. Never contains hidden hands, wall order, or seeds.
    /// </summary>
    public sealed class LocalAiWindowTimingRecord
    {
        public LocalAiWindowTimingRecord(
            string roundId,
            int seat,
            string phase,
            long stateVersion,
            string decisionId,
            string requestId,
            string profileId,
            string strategyId,
            string policyKind,
            bool isFallback,
            bool isSoftTimeout,
            bool isAuthoritativeTimeout,
            string reasonCode,
            bool authoritativeAccepted,
            string receiptStatus,
            double tableActorCaptureMs,
            double frozenToSelectedCandidateMs,
            double schedulerEvaluateMs,
            double encodeMs,
            double inferenceRunMs,
            double decodeAndResolveMs,
            double preSubmitPersistMs,
            double revalidateMs,
            double authoritativeSubmitMs,
            double postSubmitPersistMs,
            double totalWindowWallMs,
            bool hasEffectiveDeadline = false,
            long? effectiveDeadlineMillis = null,
            long? submitStartClockMs = null,
            long? submitCompleteClockMs = null,
            long? commitDeadlineMarginMs = null,
            long? acceptDeadlineMarginMs = null,
            bool submittedToActor = false)
        {
            RoundId = roundId ?? string.Empty;
            Seat = seat;
            Phase = phase ?? string.Empty;
            StateVersion = stateVersion;
            DecisionId = decisionId ?? string.Empty;
            RequestId = requestId ?? string.Empty;
            ProfileId = profileId ?? string.Empty;
            StrategyId = strategyId ?? string.Empty;
            PolicyKind = policyKind ?? string.Empty;
            IsFallback = isFallback;
            IsSoftTimeout = isSoftTimeout;
            IsAuthoritativeTimeout = isAuthoritativeTimeout;
            ReasonCode = reasonCode ?? string.Empty;
            AuthoritativeAccepted = authoritativeAccepted;
            ReceiptStatus = receiptStatus ?? string.Empty;
            TableActorCaptureMs = tableActorCaptureMs;
            FrozenToSelectedCandidateMs = frozenToSelectedCandidateMs;
            SchedulerEvaluateMs = schedulerEvaluateMs;
            EncodeMs = encodeMs;
            InferenceRunMs = inferenceRunMs;
            DecodeAndResolveMs = decodeAndResolveMs;
            PreSubmitPersistMs = preSubmitPersistMs;
            RevalidateMs = revalidateMs;
            AuthoritativeSubmitMs = authoritativeSubmitMs;
            PostSubmitPersistMs = postSubmitPersistMs;
            TotalWindowWallMs = totalWindowWallMs;
            HasEffectiveDeadline = hasEffectiveDeadline;
            EffectiveDeadlineMillis = effectiveDeadlineMillis;
            SubmitStartClockMs = submitStartClockMs;
            SubmitCompleteClockMs = submitCompleteClockMs;
            CommitDeadlineMarginMs = commitDeadlineMarginMs;
            AcceptDeadlineMarginMs = acceptDeadlineMarginMs;
            SubmittedToActor = submittedToActor;
        }

        public string RoundId { get; }
        public int Seat { get; }
        public string Phase { get; }
        public long StateVersion { get; }
        public string DecisionId { get; }
        public string RequestId { get; }
        public string ProfileId { get; }
        public string StrategyId { get; }
        public string PolicyKind { get; }
        public bool IsFallback { get; }
        public bool IsSoftTimeout { get; }
        public bool IsAuthoritativeTimeout { get; }
        public string ReasonCode { get; }
        public bool AuthoritativeAccepted { get; }
        public string ReceiptStatus { get; }
        public double TableActorCaptureMs { get; }
        public double FrozenToSelectedCandidateMs { get; }
        public double SchedulerEvaluateMs { get; }
        public double EncodeMs { get; }
        public double InferenceRunMs { get; }
        public double DecodeAndResolveMs { get; }
        public double PreSubmitPersistMs { get; }
        public double RevalidateMs { get; }
        public double AuthoritativeSubmitMs { get; }
        public double PostSubmitPersistMs { get; }
        public double TotalWindowWallMs { get; }
        public bool HasEffectiveDeadline { get; }
        public long? EffectiveDeadlineMillis { get; }
        public long? SubmitStartClockMs { get; }
        public long? SubmitCompleteClockMs { get; }
        public long? CommitDeadlineMarginMs { get; }
        public long? AcceptDeadlineMarginMs { get; }
        public bool SubmittedToActor { get; }
    }

    /// <summary>Receives sanitized per-window AI latency measurements.</summary>
    public interface ILocalAiTimingObserver
    {
        void OnWindowTimed(LocalAiWindowTimingRecord record);
    }

    /// <summary>
    /// Sanitized per-seat AI binding summary exposed by <see cref="LocalTableRoom"/> for validation
    /// and batch telemetry. Never exposes hidden hands, wall order, or strategy seeds.
    /// </summary>
    public sealed class LocalAiSeatBindingSnapshot
    {
        public LocalAiSeatBindingSnapshot(
            int seat,
            string profileId,
            string requestedStrategyId,
            string effectiveStrategyId,
            string modelVersion,
            string fallbackStrategyId,
            bool usesModelInference,
            bool isDegradedFallback,
            string fallbackReason,
            bool cheatsEnabled)
        {
            Seat = seat;
            ProfileId = profileId ?? string.Empty;
            RequestedStrategyId = requestedStrategyId ?? string.Empty;
            EffectiveStrategyId = effectiveStrategyId ?? string.Empty;
            ModelVersion = modelVersion ?? string.Empty;
            FallbackStrategyId = fallbackStrategyId ?? string.Empty;
            UsesModelInference = usesModelInference;
            IsDegradedFallback = isDegradedFallback;
            FallbackReason = fallbackReason ?? string.Empty;
            CheatsEnabled = cheatsEnabled;
        }

        public int Seat { get; }

        public string ProfileId { get; }

        public string RequestedStrategyId { get; }

        public string EffectiveStrategyId { get; }

        public string ModelVersion { get; }

        public string FallbackStrategyId { get; }

        public bool UsesModelInference { get; }

        public bool IsDegradedFallback { get; }

        public string FallbackReason { get; }

        public bool CheatsEnabled { get; }
    }
}
