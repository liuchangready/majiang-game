using System;
using System.Collections.Generic;
using Mahjong.Ai;

namespace Mahjong.LocalHost
{
    /// <summary>
    /// Immutable snapshot of the seven frozen <c>ai-tensor-contract-v1</c> input tensors
    /// produced from one atomic authority capture for offline dataset export.
    /// </summary>
    public sealed class AiEncodedInputsSnapshot
    {
        public AiEncodedInputsSnapshot(
            float[] boardFeatures,
            float[] legalActionFeatures,
            float[] legalActionMask,
            float[] cheatContext,
            float[] characterStyle,
            float[] cheatOptionFeatures,
            float[] cheatOptionMask)
        {
            BoardFeatures = boardFeatures ?? throw new ArgumentNullException(nameof(boardFeatures));
            LegalActionFeatures = legalActionFeatures ?? throw new ArgumentNullException(nameof(legalActionFeatures));
            LegalActionMask = legalActionMask ?? throw new ArgumentNullException(nameof(legalActionMask));
            CheatContext = cheatContext ?? throw new ArgumentNullException(nameof(cheatContext));
            CharacterStyle = characterStyle ?? throw new ArgumentNullException(nameof(characterStyle));
            CheatOptionFeatures = cheatOptionFeatures ?? throw new ArgumentNullException(nameof(cheatOptionFeatures));
            CheatOptionMask = cheatOptionMask ?? throw new ArgumentNullException(nameof(cheatOptionMask));

            if (BoardFeatures.Length != AiFeatureEncoder.BoardLength)
                throw new ArgumentException("Invalid BoardFeatures length.", nameof(boardFeatures));
            if (LegalActionFeatures.Length != AiFeatureEncoder.LegalActionFeaturesLength)
                throw new ArgumentException("Invalid LegalActionFeatures length.", nameof(legalActionFeatures));
            if (LegalActionMask.Length != AiFeatureEncoder.LegalActionMaskLength)
                throw new ArgumentException("Invalid LegalActionMask length.", nameof(legalActionMask));
            if (CheatContext.Length != AiFeatureEncoder.CheatContextDim)
                throw new ArgumentException("Invalid CheatContext length.", nameof(cheatContext));
            if (CharacterStyle.Length != AiFeatureEncoder.StyleDim)
                throw new ArgumentException("Invalid CharacterStyle length.", nameof(characterStyle));
            if (CheatOptionFeatures.Length != AiFeatureEncoder.CheatOptionFeaturesLength)
                throw new ArgumentException("Invalid CheatOptionFeatures length.", nameof(cheatOptionFeatures));
            if (CheatOptionMask.Length != AiFeatureEncoder.CheatOptionMaskLength)
                throw new ArgumentException("Invalid CheatOptionMask length.", nameof(cheatOptionMask));
        }

        public float[] BoardFeatures { get; }

        public float[] LegalActionFeatures { get; }

        public float[] LegalActionMask { get; }

        public float[] CheatContext { get; }

        public float[] CharacterStyle { get; }

        public float[] CheatOptionFeatures { get; }

        public float[] CheatOptionMask { get; }

        public static AiEncodedInputsSnapshot CloneFrom(AiEncodedBuffers buffers)
        {
            if (buffers == null) throw new ArgumentNullException(nameof(buffers));
            return new AiEncodedInputsSnapshot(
                (float[])buffers.BoardFeatures.Clone(),
                (float[])buffers.LegalActionFeatures.Clone(),
                (float[])buffers.LegalActionMask.Clone(),
                (float[])buffers.CheatContext.Clone(),
                (float[])buffers.CharacterStyle.Clone(),
                (float[])buffers.CheatOptionFeatures.Clone(),
                (float[])buffers.CheatOptionMask.Clone());
        }
    }

    /// <summary>
    /// Authorized per-window dataset export record emitted by <see cref="LocalTableDriver"/>
    /// strictly from the same atomic capture used for evaluation and authoritative submission.
    /// Contains zero hidden opponent tiles, wall order, or seeds.
    /// </summary>
    public sealed class LocalAiDatasetWindowTrace
    {
        public LocalAiDatasetWindowTrace(
            string roomId,
            string roundId,
            int seat,
            string phase,
            AiEncodingWindowKind windowKind,
            string actionHead,
            long stateVersion,
            long? authoritativeStateVersionAfter,
            long? eventSeq,
            long controlEpoch,
            long recoveryGeneration,
            string decisionId,
            string offerId,
            string windowId,
            string requestId,
            string windowKey,
            string profileId,
            string strategyId,
            string policyKind,
            string teacherOrModelVersion,
            int legalOptionCount,
            int selectedIndex,
            string selectedOptionId,
            string selectedCapabilityId,
            int optionCost,
            string decisionStatus,
            bool authoritativeAccepted,
            string receiptStatus,
            bool replayed,
            string reasonCode,
            string fallbackReasonCode,
            bool isFallback,
            bool isSoftTimeout,
            bool isAuthoritativeTimeout,
            bool isRejected,
            bool isCapacityOverflow,
            bool hasBehaviorLogProb,
            float behaviorLogProb,
            bool hasValueEstimate,
            float valueEstimate,
            bool encodedInputsValid,
            AiEncodedInputsSnapshot? inputs,
            LocalAiDatasetActionEvidence? actionEvidence = null)
        {
            RoomId = roomId ?? string.Empty;
            RoundId = roundId ?? string.Empty;
            Seat = seat;
            Phase = phase ?? string.Empty;
            WindowKind = windowKind;
            ActionHead = actionHead ?? string.Empty;
            StateVersion = stateVersion;
            AuthoritativeStateVersionAfter = authoritativeStateVersionAfter;
            EventSeq = eventSeq;
            ControlEpoch = controlEpoch;
            RecoveryGeneration = recoveryGeneration;
            DecisionId = decisionId ?? string.Empty;
            OfferId = offerId ?? string.Empty;
            WindowId = windowId ?? string.Empty;
            RequestId = requestId ?? string.Empty;
            WindowKey = windowKey ?? string.Empty;
            ProfileId = profileId ?? string.Empty;
            StrategyId = strategyId ?? string.Empty;
            PolicyKind = policyKind ?? string.Empty;
            TeacherOrModelVersion = teacherOrModelVersion ?? string.Empty;
            LegalOptionCount = legalOptionCount;
            SelectedIndex = selectedIndex;
            SelectedOptionId = selectedOptionId ?? string.Empty;
            SelectedCapabilityId = selectedCapabilityId ?? string.Empty;
            OptionCost = optionCost;
            DecisionStatus = decisionStatus ?? string.Empty;
            AuthoritativeAccepted = authoritativeAccepted;
            ReceiptStatus = receiptStatus ?? string.Empty;
            Replayed = replayed;
            ReasonCode = reasonCode ?? string.Empty;
            FallbackReasonCode = fallbackReasonCode ?? string.Empty;
            IsFallback = isFallback;
            IsSoftTimeout = isSoftTimeout;
            IsAuthoritativeTimeout = isAuthoritativeTimeout;
            IsRejected = isRejected;
            IsCapacityOverflow = isCapacityOverflow;
            HasBehaviorLogProb = hasBehaviorLogProb;
            BehaviorLogProb = behaviorLogProb;
            HasValueEstimate = hasValueEstimate;
            ValueEstimate = valueEstimate;
            EncodedInputsValid = encodedInputsValid;
            Inputs = inputs;
            ActionEvidence = actionEvidence;
        }

        public string RoomId { get; }
        public string RoundId { get; }
        public int Seat { get; }
        public string Phase { get; }
        public AiEncodingWindowKind WindowKind { get; }
        public string ActionHead { get; }
        public long StateVersion { get; }
        public long? AuthoritativeStateVersionAfter { get; }
        public long? EventSeq { get; }
        public long ControlEpoch { get; }
        public long RecoveryGeneration { get; }
        public string DecisionId { get; }
        public string OfferId { get; }
        public string WindowId { get; }
        public string RequestId { get; }
        public string WindowKey { get; }
        public string ProfileId { get; }
        public string StrategyId { get; }
        public string PolicyKind { get; }
        public string TeacherOrModelVersion { get; }
        public int LegalOptionCount { get; }
        public int SelectedIndex { get; }
        public string SelectedOptionId { get; }
        public string SelectedCapabilityId { get; }
        public int OptionCost { get; }
        public string DecisionStatus { get; }
        public bool AuthoritativeAccepted { get; }
        public string ReceiptStatus { get; }
        public bool Replayed { get; }
        public string ReasonCode { get; }
        public string FallbackReasonCode { get; }
        public bool IsFallback { get; }
        public bool IsSoftTimeout { get; }
        public bool IsAuthoritativeTimeout { get; }
        public bool IsRejected { get; }
        public bool IsCapacityOverflow { get; }
        public bool HasBehaviorLogProb { get; }
        public float BehaviorLogProb { get; }
        public bool HasValueEstimate { get; }
        public float ValueEstimate { get; }
        public bool EncodedInputsValid { get; }
        public AiEncodedInputsSnapshot? Inputs { get; }

        public LocalAiDatasetActionEvidence? ActionEvidence { get; }
    }

    /// <summary>
    /// Frozen legal candidate descriptor captured for an authorized seat window so
    /// PPO action-binding sidecars can distinguish candidates of the same action kind.
    /// </summary>
    public sealed class LocalAiDatasetCandidateAction
    {
        public LocalAiDatasetCandidateAction(
            int slot,
            string kind,
            string optionId,
            int? tileId,
            int[] tileIds,
            string? kanKind = null,
            string? abortiveDraw = null)
        {
            Slot = slot;
            Kind = kind ?? string.Empty;
            OptionId = optionId ?? string.Empty;
            TileId = tileId;
            TileIds = tileIds ?? Array.Empty<int>();
            KanKind = kanKind;
            AbortiveDraw = abortiveDraw;
        }

        public int Slot { get; }
        public string Kind { get; }
        public string OptionId { get; }
        public int? TileId { get; }
        public int[] TileIds { get; }
        public string? KanKind { get; }
        public string? AbortiveDraw { get; }
    }

    /// <summary>
    /// Authoritative command/payload binding for an authorized seat submission.
    /// Never contains opponent hidden hands, wall order, or seeds.
    /// </summary>
    public sealed class LocalAiDatasetActionEvidence
    {
        public LocalAiDatasetActionEvidence(
            IReadOnlyList<LocalAiDatasetCandidateAction> frozenLegalActions,
            string commandApi,
            string commandAction,
            int? commandTileId,
            int[] commandMeldTileIds,
            string payloadSha256,
            string? abortiveDrawReason = null)
        {
            FrozenLegalActions = frozenLegalActions ?? Array.Empty<LocalAiDatasetCandidateAction>();
            CommandApi = commandApi ?? string.Empty;
            CommandAction = commandAction ?? string.Empty;
            CommandTileId = commandTileId;
            CommandMeldTileIds = commandMeldTileIds ?? Array.Empty<int>();
            PayloadSha256 = payloadSha256 ?? string.Empty;
            AbortiveDrawReason = abortiveDrawReason;
        }

        public IReadOnlyList<LocalAiDatasetCandidateAction> FrozenLegalActions { get; }
        public string CommandApi { get; }
        public string CommandAction { get; }
        public int? CommandTileId { get; }
        public int[] CommandMeldTileIds { get; }
        public string PayloadSha256 { get; }
        public string? AbortiveDrawReason { get; }
    }

    /// <summary>
    /// Authoritative receipt reconciliation update for an unresolved pending request, used
    /// by offline dataset exporters to update status and deduplicate replays by request ID.
    /// </summary>
    public sealed class LocalAiDatasetReconcileTrace
    {
        public LocalAiDatasetReconcileTrace(
            string roomId,
            string roundId,
            int seat,
            AiEncodingWindowKind windowKind,
            string windowKey,
            string requestId,
            bool accepted,
            string receiptStatus,
            string reasonCode,
            long? authoritativeStateVersionAfter,
            long? eventSeq)
        {
            RoomId = roomId ?? string.Empty;
            RoundId = roundId ?? string.Empty;
            Seat = seat;
            WindowKind = windowKind;
            WindowKey = windowKey ?? string.Empty;
            RequestId = requestId ?? string.Empty;
            Accepted = accepted;
            ReceiptStatus = receiptStatus ?? string.Empty;
            ReasonCode = reasonCode ?? string.Empty;
            AuthoritativeStateVersionAfter = authoritativeStateVersionAfter;
            EventSeq = eventSeq;
        }

        public string RoomId { get; }
        public string RoundId { get; }
        public int Seat { get; }
        public AiEncodingWindowKind WindowKind { get; }
        public string WindowKey { get; }
        public string RequestId { get; }
        public bool Accepted { get; }
        public string ReceiptStatus { get; }
        public string ReasonCode { get; }
        public long? AuthoritativeStateVersionAfter { get; }
        public long? EventSeq { get; }
    }

    /// <summary>
    /// Opt-in sink receiving authorized per-window encoded tensor snapshots and
    /// authoritative receipt outcomes for M2-04 dataset export.
    /// </summary>
    public interface ILocalAiDatasetObserver
    {
        void OnWindowEvaluated(LocalAiDatasetWindowTrace trace);

        void OnRequestReconciled(LocalAiDatasetReconcileTrace trace);
    }
}
