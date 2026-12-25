using System;
using System.Collections.Generic;
using System.Threading;
using Mahjong.Domain.Rules;

namespace Mahjong.Ai
{
    public static partial class Local1300V4Encoder
    {
        private static void WriteNativeTenpaiCuts(SeatFrame frame, FeatureWriter writer,
            HandAnalyzer.ModelShape shape, List<Meld> melds, SeatRiver self, bool complete, int drawn)
        {
            var o = frame.Observation;
            if (complete || o.RemainingWallCount == 0) return;
            if (self.Accepted)
            {
                if (drawn >= 0 && !ComputeNativeFuriten(frame, writer.Stop)) writer.Set(877, drawn, 1);
                return;
            }

            ulong river = 0, exhausted = 0, visited = 0;
            foreach (var e in frame.History.Events)
                if (e.Seat == o.Seat && e.Kind == VisibleEventKind.Discard)
                    river |= 1UL << ModelTileMapping.FromTile(e.Tiles[0]);
            for (int t = 0; t < 34; t++)
                if (frame.VisibleCounts[t] == 4) exhausted |= 1UL << t;
            foreach (var tile in o.MyHandTileIds)
            {
                int cut = ModelTileMapping.FromTile(tile);
                ulong bit = 1UL << cut;
                if ((visited & bit) != 0) continue;
                visited |= bit;
                if (shape.AfterCut(cut) != 0) continue;
                // A discarded wait invalidates the entire ron opportunity,
                // even when all four copies of that wait have become visible.
                ulong waits = shape.Waits(cut) & ~bit;
                if ((waits & river) != 0) continue;
                if (HasRonYaku(o, melds, tile, waits & ~exhausted)) writer.Set(877, cut, 1);
            }
        }

        // Only the tile just drawn can be used for a closed kan after
        // acceptance. Every original winning tile must still complete the hand.
        private static bool CanKanAfterRiichi(SeatFrame frame, CancellationToken token)
        {
            var o = frame.Observation;
            if (!o.MyDrawnTileId.HasValue || o.MyMelds.Count >= 4) return false;
            int drawn = ModelTileMapping.FromTile(o.MyDrawnTileId.Value);
            var counts = new SeatTileCounts(frame).Closed;
            if (counts[drawn] != 4) return false;
            if (drawn >= 27) return true;
            ulong waits = new HandAnalyzer.ModelShape(frame, token).Waits(drawn);
            if (waits == 0 || (waits & (1UL << drawn)) != 0) return false;
            counts[drawn] = 0;
            for (int t = 0; t < counts.Length; t++)
            {
                if ((waits & (1UL << t)) == 0) continue;
                counts[t]++;
                var shape = HandAnalyzer.CalculateShanten(counts, o.MyMelds.Count + 1, token);
                if (shape.Standard != -1) return false;
                counts[t]--;
            }
            return true;
        }

        /// <summary>
        /// Reconstruct the model's observation and native mask in the same seat
        /// window. Diagnostic only. Callers still need a separately validated host map.
        /// </summary>
        public static EncoderDiagnostic DiagnoseWindow(SeatFrame frame, EncoderStage stage,
            CancellationToken cancellationToken = default, int maxStates = 262144)
            => DiagnoseForecast(PrepareNativeFrame(frame, cancellationToken), stage, cancellationToken, maxStates, true, true);
    }

    public sealed partial class EncoderDiagnostic
    {
        /// <summary>Raw model action bits. Null for diagnostics that did not request a native mask.</summary>
        public IReadOnlyList<bool>? NativeMask { get; private set; }

        public bool AllRowsWritten
        {
            get
            {
                for (int row = 0; row < Local1300V4Encoder.RowCount; row++)
                    if (!WasWritten(row)) return false;
                return true;
            }
        }

        internal void ApplyNativeActions(SeatFrame frame, EncoderStage stage, CancellationToken token)
        {
            var closed = new bool[34];
            var added = new bool[34];
            // Kan selection changes the mask, but the feature columns still
            // describe the ordinary choices of the parent window.
            IReadOnlyList<bool> actions = Local1300V4Encoder.BuildNativeMask(frame,
                stage == EncoderStage.Kan ? EncoderStage.Normal : stage, closed, added, token);
            var raw = stage == EncoderStage.Kan
                ? Local1300V4Encoder.DiagnoseNativeMask(frame, stage, token) : actions;
            bool[] copy = new bool[Local1300V4Encoder.ActionCount];
            for (int i = 0; i < copy.Length; i++) copy[i] = raw[i];
            NativeMask = Array.AsReadOnly(copy);

            for (int r = 871; r <= 874; r++) writer.Broadcast(r, 0);
            for (int t = 0; t < 34; t++)
            {
                if (actions[t]) writer.Set(874, t, 1);
                writer.Set(885, t, closed[t] ? 1 : 0);
                writer.Set(886, t, added[t] ? 1 : 0);
            }
            for (int suit = 0; suit < 3; suit++)
                if (actions[34 + suit]) writer.Set(874, 4 + suit * 9, 1);
            for (int slot = 37; slot <= 41; slot++)
                writer.Broadcast(879 + slot - 37, actions[slot] ? 1 : 0);
            writer.Broadcast(884, actions[42] && actions[45] ? 1 : 0);
            writer.Broadcast(887, actions[43] ? 1 : 0);
            writer.Broadcast(888, actions[44] ? 1 : 0);

            if (stage != EncoderStage.Riichi)
            {
                // Kuikae after chi/pon can rule out an otherwise viable cut.
                for (int t = 0; t < 34; t++)
                    if (!actions[t] && !(t < 27 && t % 9 == 4 && actions[34 + t / 9]))
                        writer.Set(877, t, 0);
            }
            if (!actions[45]) return;
            var events = frame.History.Events;
            for (int i = events.Count - 1; i >= 0; i--)
            {
                var e = events[i];
                if (e.Kind != VisibleEventKind.Discard && e.Kind != VisibleEventKind.ChankanWindow) continue;
                var tile = e.Tiles[0];
                int type = ModelTileMapping.FromTile(tile);
                writer.Set(871, type, 1);
                if (tile.IsRedFive) writer.Broadcast(872, 1);
                foreach (var indicator in frame.Observation.VisibleDoraIndicators)
                    if (Local1300V4Encoder.NextDora(ModelTileMapping.FromTile(indicator)) == type)
                        writer.Broadcast(873, 1);
                return;
            }
            throw new InvalidOperationException("Missing tile for a response window.");
        }
    }
}
