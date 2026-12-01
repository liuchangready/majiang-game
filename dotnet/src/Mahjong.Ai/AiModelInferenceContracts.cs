using System;
using System.Threading;
using System.Threading.Tasks;

namespace Mahjong.Ai
{
    /// <summary>
    /// Per-call cooperative cancellation and termination handle owned exclusively by a single
    /// in-flight <see cref="IModelInferenceSession.RunAsync"/> invocation.
    /// <para>
    /// Calling <see cref="RequestTerminate"/> only signals the underlying backend to stop (for
    /// example setting <c>RunOptions.Terminate = true</c> in M2-05 ONNX Runtime or aborting a
    /// Sentis step loop); it does NOT mean the backend call has exited. The scheduler must hold
    /// both this handle and the associated <see cref="AiEncodedBuffers"/> in
    /// <c>CancelledPendingExit</c> and invoke <see cref="IDisposable.Dispose"/> only after
    /// <see cref="IModelInferenceSession.RunAsync"/> has actually returned or faulted.
    /// </para>
    /// </summary>
    public interface IModelInferenceCancelHandle : IDisposable
    {
        bool IsTerminationRequested { get; }

        void RequestTerminate();
    }

    /// <summary>
    /// Default pure-managed <see cref="IModelInferenceCancelHandle"/> for backends or stubs that
    /// observe a flag or <see cref="CancellationToken"/> without native <c>RunOptions</c>.
    /// </summary>
    public sealed class ManagedModelInferenceCancelHandle : IModelInferenceCancelHandle
    {
        private int _requested;
        private int _disposed;

        public bool IsTerminationRequested => Volatile.Read(ref _requested) != 0;

        public bool IsDisposed => Volatile.Read(ref _disposed) != 0;

        public void RequestTerminate()
        {
            Interlocked.Exchange(ref _requested, 1);
        }

        public void Dispose()
        {
            Interlocked.Exchange(ref _disposed, 1);
        }
    }

    public enum ModelInferenceStatus : byte
    {
        Succeeded = 0,
        Cancelled = 1,
        Failed = 2
    }

    /// <summary>
    /// Outcome of one <see cref="IModelInferenceSession.RunAsync"/> call. Logits are written directly
    /// into the caller-owned <see cref="AiEncodedBuffers"/>; <see cref="SelectedSlot"/> may be
    /// populated by backends or stubs that emit a chosen index directly.
    /// </summary>
    public readonly struct ModelInferenceOutcome
    {
        private ModelInferenceOutcome(
            ModelInferenceStatus status,
            int? selectedSlot,
            string reasonCode,
            float? behaviorLogProb = null,
            float? valueEstimate = null)
        {
            Status = status;
            SelectedSlot = selectedSlot;
            ReasonCode = reasonCode ?? string.Empty;
            BehaviorLogProb = behaviorLogProb;
            ValueEstimate = valueEstimate;
        }

        public ModelInferenceStatus Status { get; }

        public int? SelectedSlot { get; }

        public string ReasonCode { get; }

        public float? BehaviorLogProb { get; }

        public float? ValueEstimate { get; }

        public static ModelInferenceOutcome FromLogits() =>
            new ModelInferenceOutcome(ModelInferenceStatus.Succeeded, null, string.Empty);

        public static ModelInferenceOutcome FromSelectedSlot(int slot) =>
            new ModelInferenceOutcome(ModelInferenceStatus.Succeeded, slot, string.Empty);

        public static ModelInferenceOutcome FromSampledSlot(
            int slot,
            float behaviorLogProb,
            float? valueEstimate = null) =>
            new ModelInferenceOutcome(
                ModelInferenceStatus.Succeeded,
                slot,
                string.Empty,
                behaviorLogProb,
                valueEstimate);

        public static ModelInferenceOutcome Cancelled(string reasonCode = "INFERENCE_CANCELLED") =>
            new ModelInferenceOutcome(
                ModelInferenceStatus.Cancelled,
                null,
                string.IsNullOrWhiteSpace(reasonCode) ? "INFERENCE_CANCELLED" : reasonCode);

        public static ModelInferenceOutcome Failed(string reasonCode = "INFERENCE_FAILED") =>
            new ModelInferenceOutcome(
                ModelInferenceStatus.Failed,
                null,
                string.IsNullOrWhiteSpace(reasonCode) ? "INFERENCE_FAILED" : reasonCode);
    }

    /// <summary>
    /// Pure managed inference session boundary exposed by <c>Mahjong.Ai</c> and implemented in a
    /// host/composition root (for example ONNX Runtime CPU or Unity Sentis in M2-05).
    /// Implementations must read only the caller-owned input buffers in <paramref name="buffers"/>
    /// and write outputs only to <paramref name="buffers"/>'s output arrays until exit.
    /// </summary>
    public interface IModelInferenceSession
    {
        string ModelVersion { get; }

        AiTensorContractVersion ContractVersion { get; }

        IModelInferenceCancelHandle CreateCancelHandle();

        Task<ModelInferenceOutcome> RunAsync(
            AiEncodedBuffers buffers,
            IModelInferenceCancelHandle cancelHandle,
            CancellationToken cancellationToken);
    }

    /// <summary>
    /// Zero-allocation logit validation and masked argmax decoder for <c>ai-tensor-contract-v1</c>.
    /// Rejects non-finite outputs (<c>NaN</c> / <c>±Infinity</c>), out-of-range explicit slots,
    /// non-binary masks, and masked slot selections without mutating any state.
    /// </summary>
    public static class AiLogitDecoder
    {
        public static bool TrySelectOrdinaryIndex(
            ReadOnlySpan<float> logits,
            ReadOnlySpan<float> mask,
            int? explicitSlot,
            out int selectedIndex,
            out string reasonCode)
        {
            return TrySelectSlot(
                logits,
                mask,
                AiFeatureEncoder.OrdinaryMaxActions,
                explicitSlot,
                out selectedIndex,
                out reasonCode);
        }

        public static bool TrySelectCheatSlot(
            ReadOnlySpan<float> logits,
            ReadOnlySpan<float> mask,
            int? explicitSlot,
            out int selectedSlot,
            out string reasonCode)
        {
            return TrySelectSlot(
                logits,
                mask,
                AiFeatureEncoder.CheatTotalSlots,
                explicitSlot,
                out selectedSlot,
                out reasonCode);
        }

        private static bool TrySelectSlot(
            ReadOnlySpan<float> logits,
            ReadOnlySpan<float> mask,
            int expectedLength,
            int? explicitSlot,
            out int selectedSlot,
            out string reasonCode)
        {
            selectedSlot = -1;
            if (logits.Length != expectedLength || mask.Length != expectedLength)
            {
                reasonCode = "INVALID_OUTPUT_SHAPE";
                return false;
            }

            bool anyValid = false;
            int bestIndex = -1;
            float bestLogit = float.NegativeInfinity;

            for (int i = 0; i < expectedLength; i++)
            {
                float logit = logits[i];
                if (float.IsNaN(logit) || float.IsInfinity(logit))
                {
                    reasonCode = "NON_FINITE_MODEL_OUTPUT";
                    return false;
                }

                float m = mask[i];
                if (m != 0.0f && m != 1.0f)
                {
                    reasonCode = "INVALID_MASK_VALUE";
                    return false;
                }

                if (m == 1.0f)
                {
                    anyValid = true;
                    if (bestIndex < 0 || logit > bestLogit)
                    {
                        bestIndex = i;
                        bestLogit = logit;
                    }
                }
            }

            if (!anyValid)
            {
                reasonCode = "NO_VALID_MASK_SLOT";
                return false;
            }

            if (explicitSlot.HasValue)
            {
                int slot = explicitSlot.Value;
                if (slot < 0 || slot >= expectedLength)
                {
                    reasonCode = "MODEL_SLOT_OUT_OF_RANGE";
                    return false;
                }

                if (mask[slot] != 1.0f)
                {
                    reasonCode = "MODEL_SELECTED_MASKED_SLOT";
                    return false;
                }

                selectedSlot = slot;
                reasonCode = string.Empty;
                return true;
            }

            selectedSlot = bestIndex;
            reasonCode = string.Empty;
            return true;
        }
    }
}
