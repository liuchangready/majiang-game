using System;
using System.Collections.Generic;
using System.Threading;
using Mahjong.Domain;

namespace Mahjong.Ai
{
    /// <summary>One request, one V4 observation. No seat identity or host objects cross this interface.</summary>
    public interface IModelRunner
    {
        string ModelSha256 { get; }
        void Run(ReadOnlySpan<float> observation, ReadOnlySpan<bool> mask, Span<float> scores, CancellationToken token);
    }

    public sealed class ModelStageDiagnostic
    {
        internal ModelStageDiagnostic(EncoderStage stage, bool[] mask, float[] scores, int best)
        {
            Stage = stage;
            Mask = Array.AsReadOnly(mask);
            Scores = Array.AsReadOnly(scores);
            BestSlot = best;
        }
        public EncoderStage Stage { get; }
        public IReadOnlyList<bool> Mask { get; }
        public IReadOnlyList<float> Scores { get; }
        public int BestSlot { get; }
    }

    // A diagnostic has no authority to submit a command. Its index is relative
    // to the same immutable host list that supplied the mask.
    public sealed class BaselineDiagnostic
    {
        internal BaselineDiagnostic(SeatFrame frame, int index,
            ModelStageDiagnostic? primary, ModelStageDiagnostic? secondary)
        {
            Frame = frame;
            CandidateIndex = index;
            Primary = primary;
            Secondary = secondary;
        }
        public LayoutStatus Status => LayoutStatus.LayoutUnverified;
        internal SeatFrame Frame { get; }
        public AiObservation Observation => Frame.Observation;
        public int CandidateIndex { get; }
        public LegalActionOption Action => Observation.LegalActions[CandidateIndex];
        public ModelStageDiagnostic? Primary { get; }
        public ModelStageDiagnostic? Secondary { get; }
        public bool LastTurnPass => Primary == null;
        public int ModelCalls => Primary == null ? 0 : Secondary == null ? 1 : 2;
    }

    public sealed class NoCommonActionException : InvalidOperationException
    {
        internal NoCommonActionException() : base("No common model and host action.") { }
    }

    public sealed partial class EncoderDiagnostic
    {
        internal void CopyCompleteObservation(float[] target)
        {
            if (!AllRowsWritten || ProbabilityStatus == CurveStatus.StateLimit ||
                ProbabilityStatus == CurveStatus.NoDrawHistory)
                throw new InvalidOperationException("Incomplete diagnostic observation.");
            writer.CopyTo(target);
        }
    }

    public static partial class Local1300V4Encoder
    {
        public const string ModelSha256 = "9f97e0ef68346ffa147ed3f6b6fa22675e4a503d5f6c1c5d6e4b66630ffe41b0";
        public const int ObservationSize = RowCount * TileCount;

        /// <summary>Only the legal candidate index and actual call count cross the gameplay boundary.</summary>
        public static int SelectBaseline(SeatFrame frame, IModelRunner runner, CancellationToken token, out int modelCalls)
        {
            var result = EvaluateBaseline(frame, runner, token, 262144);
            modelCalls = result.ModelCalls;
            return result.CandidateIndex;
        }

        /// <summary>Offline baseline diagnostics without strategy bonuses or gameplay submission.</summary>
        public static BaselineDiagnostic DiagnoseBaseline(SeatFrame frame, IModelRunner runner,
            CancellationToken cancellationToken = default, int maxStates = 262144)
            => EvaluateBaseline(frame, runner, cancellationToken, maxStates);

        private static BaselineDiagnostic EvaluateBaseline(SeatFrame frame, IModelRunner runner,
            CancellationToken cancellationToken, int maxStates)
        {
            ValidateRequest(frame, runner, cancellationToken, maxStates);
            var o = frame.Observation;
            var map = MapCandidates(o, EncoderStage.Normal);
            var normal = DiagnoseWindow(frame, EncoderStage.Normal, cancellationToken, maxStates);
            if (TryLastTurnPass(frame, map, normal.NativeMask!, out int pass))
            {
                cancellationToken.ThrowIfCancellationRequested();
                return new BaselineDiagnostic(frame, pass, null, null);
            }

            var first = EvaluateStage(normal, map, EncoderStage.Normal, runner, cancellationToken);
            ModelStageDiagnostic? second = null;
            if (first.BestSlot == 37 || (first.BestSlot == 42 && HasMultipleKanTypes(o, map)))
            {
                var stage = first.BestSlot == 37 ? EncoderStage.Riichi : EncoderStage.Kan;
                second = DiagnoseScores(frame, stage, runner, cancellationToken, maxStates);
                map = MapCandidates(o, stage);
            }
            int index = map.PreferredCandidate((second ?? first).BestSlot);
            cancellationToken.ThrowIfCancellationRequested();
            return new BaselineDiagnostic(frame, index, first, second);
        }

        /// <summary>Evaluate one explicit diagnostic stage, including isolated child fixtures.</summary>
        public static ModelStageDiagnostic DiagnoseScores(SeatFrame frame, EncoderStage stage, IModelRunner runner,
            CancellationToken cancellationToken = default, int maxStates = 262144)
        {
            ValidateRequest(frame, runner, cancellationToken, maxStates);
            var map = MapCandidates(frame.Observation, stage);
            var d = DiagnoseWindow(frame, stage, cancellationToken, maxStates);
            return EvaluateStage(d, map, stage, runner, cancellationToken);
        }

        private static void ValidateRequest(SeatFrame frame, IModelRunner runner, CancellationToken token, int maxStates)
        {
            if (frame == null) throw new ArgumentNullException(nameof(frame));
            if (runner == null) throw new ArgumentNullException(nameof(runner));
            if (maxStates <= 0) throw new ArgumentOutOfRangeException(nameof(maxStates));
            token.ThrowIfCancellationRequested();
            if (!string.Equals(runner.ModelSha256, ModelSha256, StringComparison.OrdinalIgnoreCase))
                throw new InvalidOperationException("Unregistered V4 model.");
        }

        private static bool HasMultipleKanTypes(AiObservation o, EncoderActionMap map)
        {
            int type = -1;
            for (int i = 0; i < map.CandidateCount; i++)
            {
                if (map.SlotForCandidate(i) != 42) continue;
                int next = ModelTileMapping.FromTile(o.LegalActions[i].Tile!.Value);
                if (type >= 0 && type != next) return true;
                type = next;
            }
            return false;
        }

        private static ModelStageDiagnostic EvaluateStage(EncoderDiagnostic d, EncoderActionMap map,
            EncoderStage stage, IModelRunner runner, CancellationToken token)
        {
            token.ThrowIfCancellationRequested();
            var native = d.NativeMask ?? throw new InvalidOperationException("Missing native mask.");
            bool any = false;
            for (int i = 0; i < map.CandidateCount; i++)
            {
                int slot = map.SlotForCandidate(i);
                if (slot >= 0 && slot != 44 && native[slot]) { any = true; break; }
            }
            if (!any) throw new NoCommonActionException();
            bool[] mask = map.Intersect(native);
            var obs = new float[ObservationSize];
            var scores = new float[ActionCount];
            try
            {
                d.CopyCompleteObservation(obs);
                foreach (float v in obs)
                    if (!float.IsFinite(v)) throw new InvalidOperationException("Non-finite observation.");
                scores.AsSpan().Fill(float.NaN);
                runner.Run(obs, mask, scores, token);
                token.ThrowIfCancellationRequested();
                int best = -1;
                for (int i = 0; i < scores.Length; i++)
                {
                    if (mask[i] ? !float.IsFinite(scores[i]) : !float.IsNegativeInfinity(scores[i]))
                        throw new InvalidOperationException("Invalid model score or masked slot.");
                    if (mask[i] && (best < 0 || scores[i] > scores[best])) best = i;
                }
                return new ModelStageDiagnostic(stage, mask, scores, best);
            }
            catch
            {
                Array.Clear(scores, 0, scores.Length);
                throw;
            }
            finally { Array.Clear(obs, 0, obs.Length); }
        }
    }
}
