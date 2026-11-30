using System;
using Mahjong.Ai;
using Mahjong.Contracts;
using Mahjong.Domain;

namespace Mahjong.TableRuntime
{
    /// <summary>
    /// Host-only window binding separating scheduling, serial revalidation, and idempotent
    /// reconciliation metadata from tensor inputs (<c>ai-tensor-contract-v1</c> §3.3).
    /// None of these identity, epoch, deadline, or request-digest fields may enter
    /// <see cref="AiFeatureEncoder"/> tensors.
    /// </summary>
    public sealed class AiWindowBinding
    {
        public AiWindowBinding(
            string sessionId,
            string roundId,
            int seat,
            AiEncodingWindowKind windowKind,
            RoundPhase phase,
            StateVersion stateVersion,
            long controlEpoch,
            OwnerEpoch ownerEpoch,
            long recoveryGeneration,
            string? decisionId = null,
            string? offerId = null,
            string? windowId = null,
            long? decisionDeadlineMillis = null,
            long? offerDeadlineMillis = null,
            bool allowTakeoverPaidCheats = false,
            RequestScopeId? scopeId = null,
            RequestId? requestId = null,
            string? api = null,
            TablePayloadSha256? payloadSha256 = null)
        {
            if (string.IsNullOrWhiteSpace(sessionId))
            {
                throw new ArgumentException("SessionId cannot be blank.", nameof(sessionId));
            }

            if (string.IsNullOrWhiteSpace(roundId))
            {
                throw new ArgumentException("RoundId cannot be blank.", nameof(roundId));
            }

            if (seat < 0 || seat > 3)
            {
                throw new ArgumentOutOfRangeException(nameof(seat), seat, "Seat must be 0..3.");
            }

            if (controlEpoch < 0)
            {
                throw new ArgumentOutOfRangeException(nameof(controlEpoch), controlEpoch, "ControlEpoch must be non-negative.");
            }

            if (recoveryGeneration < 0)
            {
                throw new ArgumentOutOfRangeException(nameof(recoveryGeneration), recoveryGeneration, "RecoveryGeneration must be non-negative.");
            }

            SessionId = sessionId;
            RoundId = roundId;
            Seat = seat;
            WindowKind = windowKind;
            Phase = phase;
            StateVersion = stateVersion;
            ControlEpoch = controlEpoch;
            OwnerEpoch = ownerEpoch;
            RecoveryGeneration = recoveryGeneration;
            DecisionId = string.IsNullOrEmpty(decisionId) ? null : decisionId;
            OfferId = string.IsNullOrEmpty(offerId) ? null : offerId;
            WindowId = string.IsNullOrEmpty(windowId) ? null : windowId;
            DecisionDeadlineMillis = decisionDeadlineMillis;
            OfferDeadlineMillis = offerDeadlineMillis;
            EffectiveDeadlineMillis = ComputeEffectiveDeadline(decisionDeadlineMillis, offerDeadlineMillis);
            AllowTakeoverPaidCheats = allowTakeoverPaidCheats;
            ScopeId = scopeId;
            RequestId = requestId;
            Api = string.IsNullOrEmpty(api) ? null : api;
            PayloadSha256 = payloadSha256;
            WindowKey = BuildWindowKey(
                sessionId,
                roundId,
                seat,
                windowKind,
                stateVersion,
                controlEpoch,
                recoveryGeneration,
                DecisionId,
                OfferId,
                WindowId);
        }

        public string SessionId { get; }

        public string RoundId { get; }

        public int Seat { get; }

        public AiEncodingWindowKind WindowKind { get; }

        public RoundPhase Phase { get; }

        public StateVersion StateVersion { get; }

        public long ControlEpoch { get; }

        public OwnerEpoch OwnerEpoch { get; }

        public long RecoveryGeneration { get; }

        public string? DecisionId { get; }

        public string? OfferId { get; }

        public string? WindowId { get; }

        public long? DecisionDeadlineMillis { get; }

        public long? OfferDeadlineMillis { get; }

        public long? EffectiveDeadlineMillis { get; }

        public bool AllowTakeoverPaidCheats { get; }

        public RequestScopeId? ScopeId { get; }

        public RequestId? RequestId { get; }

        public string? Api { get; }

        public TablePayloadSha256? PayloadSha256 { get; }

        /// <summary>Stable frozen-window key used to enforce at-most-once model invocation.</summary>
        public string WindowKey { get; }

        public bool HasRequestIdentity =>
            ScopeId.HasValue &&
            !ScopeId.Value.IsEmpty &&
            RequestId.HasValue &&
            !RequestId.Value.IsEmpty &&
            !string.IsNullOrEmpty(Api) &&
            PayloadSha256.HasValue &&
            !PayloadSha256.Value.IsEmpty;

        public AiWindowBinding WithRequestIdentity(
            RequestScopeId? scopeId,
            RequestId requestId,
            string api,
            TablePayloadSha256 payloadSha256)
        {
            if (requestId.IsEmpty)
            {
                throw new ArgumentException("RequestId cannot be empty.", nameof(requestId));
            }

            if (string.IsNullOrWhiteSpace(api))
            {
                throw new ArgumentException("Api cannot be blank.", nameof(api));
            }

            if (payloadSha256.IsEmpty)
            {
                throw new ArgumentException("PayloadSha256 cannot be empty.", nameof(payloadSha256));
            }

            return new AiWindowBinding(
                SessionId,
                RoundId,
                Seat,
                WindowKind,
                Phase,
                StateVersion,
                ControlEpoch,
                OwnerEpoch,
                RecoveryGeneration,
                DecisionId,
                OfferId,
                WindowId,
                DecisionDeadlineMillis,
                OfferDeadlineMillis,
                AllowTakeoverPaidCheats,
                scopeId,
                requestId,
                api,
                payloadSha256);
        }

        public static AiWindowBinding FromObservation(TableAiObservationResult captured)
        {
            if (captured == null)
            {
                throw new ArgumentNullException(nameof(captured));
            }

            if (!captured.IsCaptured || captured.Observation == null)
            {
                throw new InvalidOperationException("Cannot create AiWindowBinding from an uncaptured observation.");
            }

            AiObservation obs = captured.Observation;
            return new AiWindowBinding(
                obs.SessionId,
                obs.RoundId,
                obs.Seat,
                AiEncodingWindowKind.Ordinary,
                obs.Phase,
                new StateVersion(checked((ulong)obs.StateVersion)),
                obs.ControlEpoch,
                captured.OwnerEpoch,
                captured.RecoveryGeneration,
                decisionId: obs.DecisionId,
                decisionDeadlineMillis: obs.DecisionDeadlineMillis);
        }

        public static AiWindowBinding FromCheatOpportunity(
            TableAiCheatOpportunity opportunity,
            string sessionId,
            RoundPhase phase,
            bool allowTakeoverPaidCheats)
        {
            if (opportunity == null)
            {
                throw new ArgumentNullException(nameof(opportunity));
            }

            AiCheatOpportunity view = opportunity.View;
            AiEncodingWindowKind kind = view.IsOfferChoice
                ? AiEncodingWindowKind.CheatPaidOffer
                : AiEncodingWindowKind.CheatOptionalActivation;

            return new AiWindowBinding(
                sessionId,
                opportunity.RoundId,
                opportunity.Seat,
                kind,
                phase,
                new StateVersion(checked((ulong)opportunity.StateVersion)),
                opportunity.ControlEpoch,
                opportunity.OwnerEpoch,
                opportunity.RecoveryGeneration,
                decisionId: opportunity.DecisionId?.Value,
                offerId: opportunity.OfferId,
                windowId: opportunity.WindowId,
                decisionDeadlineMillis: opportunity.DeadlineMillis,
                offerDeadlineMillis: opportunity.OfferDeadlineMillis,
                allowTakeoverPaidCheats: allowTakeoverPaidCheats);
        }

        private static long? ComputeEffectiveDeadline(long? decisionDeadline, long? offerDeadline)
        {
            if (decisionDeadline.HasValue && offerDeadline.HasValue)
            {
                return Math.Min(decisionDeadline.Value, offerDeadline.Value);
            }

            return decisionDeadline ?? offerDeadline;
        }

        private static string BuildWindowKey(
            string sessionId,
            string roundId,
            int seat,
            AiEncodingWindowKind kind,
            StateVersion stateVersion,
            long controlEpoch,
            long recoveryGeneration,
            string? decisionId,
            string? offerId,
            string? windowId)
        {
            string kindTag = kind == AiEncodingWindowKind.Ordinary ? "ORD" : "CHT";
            string effectiveDecision = kind == AiEncodingWindowKind.Ordinary ? (decisionId ?? string.Empty) : string.Empty;
            string isOffer = kind == AiEncodingWindowKind.CheatPaidOffer ? "1" : "0";
            return string.Concat(
                kindTag,
                "|",
                sessionId,
                "|",
                roundId,
                "|",
                seat.ToString(System.Globalization.CultureInfo.InvariantCulture),
                "|",
                stateVersion.Value.ToString(System.Globalization.CultureInfo.InvariantCulture),
                "|",
                controlEpoch.ToString(System.Globalization.CultureInfo.InvariantCulture),
                "|",
                recoveryGeneration.ToString(System.Globalization.CultureInfo.InvariantCulture),
                "|",
                isOffer,
                "|",
                effectiveDecision,
                "|",
                offerId ?? string.Empty,
                "|",
                windowId ?? string.Empty);
        }
    }

    public enum AiReceiptReconcileStatus : byte
    {
        NotFound = 0,
        Reconciled = 1,
        Conflict = 2,
        Failed = 3
    }

    /// <summary>
    /// Outcome of reconciling an unresolved AI submission using its original request identity.
    /// </summary>
    public sealed class AiReceiptReconcileResult
    {
        private AiReceiptReconcileResult(
            AiReceiptReconcileStatus status,
            string reasonCode,
            string detail,
            TableOperationResult? receiptResult)
        {
            Status = status;
            ReasonCode = reasonCode ?? string.Empty;
            Detail = detail ?? string.Empty;
            ReceiptResult = receiptResult;
        }

        public AiReceiptReconcileStatus Status { get; }

        public string ReasonCode { get; }

        public string Detail { get; }

        public TableOperationResult? ReceiptResult { get; }

        public static AiReceiptReconcileResult NotFound() =>
            new AiReceiptReconcileResult(AiReceiptReconcileStatus.NotFound, string.Empty, string.Empty, null);

        public static AiReceiptReconcileResult Reconciled(TableOperationResult receiptResult, string detail = "Original request receipt reconciled.") =>
            new AiReceiptReconcileResult(
                AiReceiptReconcileStatus.Reconciled,
                receiptResult.ReasonCode,
                detail,
                receiptResult);

        public static AiReceiptReconcileResult Conflict(string detail) =>
            new AiReceiptReconcileResult(
                AiReceiptReconcileStatus.Conflict,
                TableRuntimeReasonCode.CheatRequestIdConflict,
                detail,
                null);

        public static AiReceiptReconcileResult Failed(string reasonCode, string detail) =>
            new AiReceiptReconcileResult(AiReceiptReconcileStatus.Failed, reasonCode, detail, null);
    }

    public enum TableAiInvalidationKind : byte
    {
        StateAdvanced = 0,
        ControlChanged = 1,
        RecoveryStarted = 2,
        RecoveryCompleted = 3,
        LeaseLost = 4,
        Faulted = 5,
        Closed = 6
    }

    public readonly struct TableAiWindowInvalidation
    {
        public TableAiWindowInvalidation(
            TableAiInvalidationKind kind,
            string roundId,
            StateVersion stateVersion,
            int? seat,
            long? controlEpoch,
            long recoveryGeneration,
            string reason)
        {
            Kind = kind;
            RoundId = roundId ?? string.Empty;
            StateVersion = stateVersion;
            Seat = seat;
            ControlEpoch = controlEpoch;
            RecoveryGeneration = recoveryGeneration;
            Reason = reason ?? string.Empty;
        }

        public TableAiInvalidationKind Kind { get; }

        public string RoundId { get; }

        public StateVersion StateVersion { get; }

        public int? Seat { get; }

        public long? ControlEpoch { get; }

        public long RecoveryGeneration { get; }

        public string Reason { get; }
    }
}
