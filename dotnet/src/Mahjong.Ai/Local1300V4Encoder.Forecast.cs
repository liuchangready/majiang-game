namespace Mahjong.Ai
{
    public static partial class Local1300V4Encoder
    {
        private static void DescribeForecast(LayoutBuilder layout)
        {
            layout.Define(889, 2, "forecast.maxValue", "scale, broadcast", "single-player forecast", "current maximum EV divided by 100000 and 30000, capped at 1; P3.2 diagnostic", "unverified", "all", "see AI_ENCODER_P32");
            layout.Define(891, 34, "forecast.discardDraws", "discard tile row, draw tile column", "14-tile hand and visible tiles", "provisional improving draws after a discard retaining minimum shanten", "0 or 1", "all", "READY and synthetic round comparison");
            layout.Define(925, 34, "forecast.otherDiscardDraws", "discard tile row, draw tile column", "14-tile hand and visible tiles", "provisional improving draws after a discard increasing shanten when minimum is at least four", "0 or 1", "all", "synthetic round comparison, high distance");
            layout.Define(959, 1, "forecast.bestDiscard", "tile", "single-player forecast", "preserve shanten, maximize remaining improving tiles, then discard priority; P3.2 diagnostic", "0 or 1 observed", "all", "synthetic rounds including ties");
            layout.Define(960, 1, "forecast.currentDraws", "draw tile", "13-tile effective draws", "improving draws under distinct-pair semantics", "0 or 1", "all", "synthetic 13-tile initial and ready hands; visibility and stage holdouts missing");
            layout.Define(961, 17, "forecast.tenpaiCurve", "horizon, discard tile or broadcast", "single-player forecast", "closed ready or one away; optional multi-step diagnostic, see P3.1", "unverified", "all", "READY and synthetic rounds, partial");
            layout.Define(978, 17, "forecast.winCurve", "horizon, discard tile or broadcast", "single-player forecast", "closed ready hand; optional multi-step diagnostic, see P3.1", "unverified", "all", "synthetic initial hands; no holdout");
            layout.Define(995, 17, "forecast.valueCurve", "horizon, discard tile or broadcast", "single-player forecast", "relative to current maximum EV, zero when maximum below 1; P3.2 diagnostic", "unverified", "all", "see AI_ENCODER_P32");
        }

        private static int ForecastTurns(SeatFrame frame, int draws, bool discard)
        {
            var o = frame.Observation;
            int untilTurn = 0;
            if (!discard)
            {
                for (int i = frame.History.Events.Count - 1; i >= 0; i--)
                {
                    var e = frame.History.Events[i];
                    if (e.Kind != VisibleEventKind.Discard && e.Kind != VisibleEventKind.ChankanWindow) continue;
                    untilTurn = ModelTileMapping.RelativeSeat(e.Seat, o.Seat);
                    break;
                }
            }
            return System.Math.Max(0, (70 - draws - untilTurn) / 4);
        }

        private static void WriteForecast(SeatFrame frame, HandAnalyzer.ModelShape shape, FeatureWriter writer, int draws)
        {
            var o = frame.Observation;
            bool discard = o.MyHandTileIds.Count + o.MyMelds.Count * 3 == 14;
            int current = shape.AfterCut(-1);
            int turns = ForecastTurns(frame, draws, discard);
            int unknown = 136;
            foreach (int count in frame.VisibleCounts) unknown -= count;
            for (int row = 891; row <= 958; row++) writer.MarkRow(row);
            writer.MarkRow(960);

            // No subsequent personal draw, or a completed hand, has no advance matrix.
            // Winning points are still unknown and must never be inferred from this.
            if (turns == 0 || current < 0)
            {
                writer.MarkRow(959);
                return;
            }
            bool nearReady = current <= 1 && draws != 0 && o.MyMelds.Count == 0;
            if (nearReady)
                for (int row = 961; row < (current == 0 ? 995 : 978); row++) writer.MarkRow(row);
            if (current >= 4)
            {
                // In the high-distance mode the black box emits the two distinct
                // advance matrices and has no value or probability curves.
                writer.Broadcast(889, 0);
                writer.Broadcast(890, 0);
                for (int row = 961; row <= 1011; row++) writer.MarkRow(row);
            }

            int WriteDraws(int cut, int after, int row)
            {
                ulong improves = shape.Improving(cut, after);
                int outs = 0;
                for (int t = 0; t < 34; t++)
                {
                    if ((improves & (1UL << t)) == 0 || frame.VisibleCounts[t] == 4) continue;
                    writer.Set(row, t, 1);
                    outs += 4 - frame.VisibleCounts[t];
                }
                if (nearReady && after == current)
                {
                    // The last entry is a single draw. Earlier entries include
                    // that draw and every additional chance back to the present.
                    double miss = 1;
                    for (int i = turns - 1; i >= 0; i--)
                    {
                        miss *= 1 - (double)outs / (unknown - i);
                        if (cut < 0)
                        {
                            writer.Broadcast(961 + i, current == 0 ? 1 : (float)(1 - miss));
                            if (current == 0) writer.Broadcast(978 + i, (float)(1 - miss));
                        }
                        else
                        {
                            writer.Set(961 + i, cut, current == 0 ? 1 : (float)(1 - miss));
                            if (current == 0) writer.Set(978 + i, cut, (float)(1 - miss));
                        }
                    }
                }
                return outs;
            }

            if (!discard)
            {
                WriteDraws(-1, current, 960);
                writer.MarkRow(959);
                return;
            }
            // After riichi the reference first removes the most recent draw,
            // then maps the resulting 13-tile forecast back to that cut alone.
            if (writer.NativeWindow && o.MyDrawnTileId.HasValue)
            {
                foreach (var e in frame.History.Events)
                {
                    if (e.Kind != VisibleEventKind.RiichiAccepted || e.Seat != o.Seat) continue;
                    int forced = ModelTileMapping.FromTile(o.MyDrawnTileId.Value);
                    WriteDraws(forced, shape.AfterCut(forced), 891 + forced);
                    return;
                }
            }
            var visited = new bool[34];
            int largest = -1, best = -1, choices = 0;
            foreach (var tile in o.MyHandTileIds)
            {
                int cut = ModelTileMapping.FromTile(tile);
                if (visited[cut]) continue;
                visited[cut] = true;
                int after = shape.AfterCut(cut);
                if (after == current)
                {
                    choices++;
                    int outs = WriteDraws(cut, after, 891 + cut);
                    if (outs > largest) { largest = outs; best = cut; }
                    else if (outs == largest) best = -1;
                }
                else if (current >= 4) WriteDraws(cut, after, 925 + cut);
            }
            // The full forecast resolves ties separately using the model discard priority.
            if (best >= 0 && (current >= 4 || choices == 1)) writer.Set(959, best, 1);
        }
    }
}
