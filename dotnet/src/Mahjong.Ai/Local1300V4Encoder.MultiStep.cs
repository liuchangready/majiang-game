using System;
using System.Threading;
using Mahjong.Domain;

namespace Mahjong.Ai
{
    public enum CurveStatus
    {
        NotRequested, NoDrawHistory, NoFutureTurns, CompletedHand, HighDistance,
        StateLimit, Estimated, ChoiceSensitive, MultipleIndicators
    }

    public sealed partial class EncoderDiagnostic
    {
        public CurveStatus ProbabilityStatus { get; private set; }
        public int ForecastTurns { get; private set; }

        internal void ApplyExpectedValue(ForecastResult? forecast, int mostOuts, double maximum)
        {
            if (forecast != null)
                foreach (var curve in forecast.Curves.Values)
                    maximum = Math.Max(maximum, curve.Points[0]);

            writer.Broadcast(889, (float)Math.Min(1, maximum / 100000));
            writer.Broadcast(890, (float)Math.Min(1, maximum / 30000));
            writer.Broadcast(959, 0);
            if (mostOuts >= 0) writer.Set(959, mostOuts, 1);
            for (int i = 0; i < 17; i++) writer.Broadcast(995 + i, 0);
            if (forecast == null || maximum < 1) return;
            float scale = 1f / (float)maximum;
            foreach (var item in forecast.Curves)
            {
                for (int i = 0; i < ForecastTurns && item.Value.Ready[i] > 0; i++)
                {
                    float value = Math.Min(1f, (float)item.Value.Points[i] * scale);
                    if (item.Key < 0) writer.Broadcast(995 + i, value);
                    else writer.Set(995 + i, item.Key, value);
                }
            }
        }

        // Only a completed forecast can replace the two diagnostic blocks. Both
        // are published together. A cancelled calculation never returns a frame.
        internal void ApplyForecast(CurveStatus status, int turns, ForecastResult? result = null)
        {
            ProbabilityStatus = status;
            ForecastTurns = turns;
            if (result == null && status != CurveStatus.NoFutureTurns && status != CurveStatus.CompletedHand) return;
            for (int i = 0; i < 17; i++)
            {
                writer.Broadcast(961 + i, 0);
                writer.Broadcast(978 + i, 0);
            }
            if (result == null) return;
            foreach (var item in result.Curves)
            {
                for (int i = 0; i < turns && item.Value.Ready[i] > 0; i++)
                {
                    Set(961 + i, item.Key, item.Value.Ready[i]);
                    Set(978 + i, item.Key, item.Value.Win[i]);
                }
            }

            void Set(int row, int cut, double p)
            {
                if (p < -1e-9 || p > 1 + 1e-9 || double.IsNaN(p))
                    throw new InvalidOperationException("Invalid probability.");
                float value = (float)Math.Min(1, Math.Max(0, p));
                if (cut < 0) writer.Broadcast(row, value);
                else writer.Set(row, cut, value);
            }
        }
    }

    public static partial class Local1300V4Encoder
    {
        /// <summary>
        /// Opt-in probability diagnostics. Subsequent cuts use a provisional
        /// point estimate, splitting red draws and weighting possible hidden indicators.
        /// The production layout guard remains in effect.
        /// </summary>
        public static EncoderDiagnostic DiagnoseMultiStep(SeatFrame frame, EncoderStage stage,
            CancellationToken cancellationToken = default, int maxStates = 262144)
            => DiagnoseForecast(frame, stage, cancellationToken, maxStates, false);

        /// <summary>Opt-in EV and probability curves from the same search. Does not enable inference.</summary>
        public static EncoderDiagnostic DiagnoseExpectedValue(SeatFrame frame, EncoderStage stage,
            CancellationToken cancellationToken = default, int maxStates = 262144)
            => DiagnoseForecast(frame, stage, cancellationToken, maxStates, true);

        private static EncoderDiagnostic DiagnoseForecast(SeatFrame frame, EncoderStage stage,
            CancellationToken cancellationToken, int maxStates, bool includePoints, bool nativeWindow = false)
        {
            if (maxStates < 1) throw new ArgumentOutOfRangeException(nameof(maxStates));
            var d = DiagnoseCore(frame, stage, cancellationToken, nativeWindow);
            if (nativeWindow) d.ApplyNativeActions(frame, stage, cancellationToken);
            var o = frame.Observation;
            int draws = 0;
            foreach (var e in frame.History.Events)
                if (e.Kind is VisibleEventKind.Draw or VisibleEventKind.DealerDraw or VisibleEventKind.RinshanDraw)
                    draws++;
            bool discard = o.MyHandTileIds.Count + o.MyMelds.Count * 3 == 14;
            int turns = ForecastTurns(frame, draws, discard);
            var shapes = new ForecastShapes(frame, cancellationToken);
            var counts = new int[34];
            var unseen = new int[34];
            foreach (TileId tile in o.MyHandTileIds) counts[ModelTileMapping.FromTile(tile)]++;
            for (int t = 0; t < 34; t++) unseen[t] = 4 - frame.VisibleCounts[t];
            int distance = shapes.Distance(counts);
            ForecastResult? forecast = null;
            if (draws == 0) d.ApplyForecast(CurveStatus.NoDrawHistory, 0);
            else if (turns == 0) d.ApplyForecast(CurveStatus.NoFutureTurns, 0);
            else if (distance < 0) d.ApplyForecast(CurveStatus.CompletedHand, turns);
            else if (distance > 3) d.ApplyForecast(CurveStatus.HighDistance, turns);
            else
            {
                // The model describes all distance-preserving cuts. Host candidate
                // filtering is a separate operation and cannot authorize a new action.
                var result = MultiStepForecast.Calculate(counts, unseen, (1UL << 34) - 1,
                    shapes, turns, cancellationToken, maxStates);
                if (!result.Covered) d.ApplyForecast(CurveStatus.StateLimit, turns);
                else
                {
                    forecast = result;
                    d.ApplyForecast(shapes.MultipleIndicators && (includePoints || result.ChoiceSensitive)
                            ? CurveStatus.MultipleIndicators
                            : result.ChoiceSensitive ? CurveStatus.ChoiceSensitive : CurveStatus.Estimated,
                        turns, result);
                }
            }
            if (includePoints && d.ProbabilityStatus != CurveStatus.NoDrawHistory
                && d.ProbabilityStatus != CurveStatus.StateLimit)
            {
                bool terminal = turns == 0 || distance < 0;
                int cut = discard && !terminal ? MultiStepForecast.MostOuts(counts, unseen, shapes) : -1;
                d.ApplyExpectedValue(forecast, cut, terminal ? shapes.MinimumWin(frame, d.NativeMask?[43]) : 0);
            }
            cancellationToken.ThrowIfCancellationRequested();
            return d;
        }
    }
}
