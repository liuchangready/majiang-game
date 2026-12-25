using System;
using System.Threading;
using System.Collections.Generic;
using Mahjong.Domain;

namespace Mahjong.Ai
{
    public static partial class Local1300V4Encoder
    {
        // Chi/pon retain the waits from the preceding own hand update.
        private static bool TryNativePostCallWaits(SeatFrame frame, CancellationToken token,
            out bool available, out ulong waits, out bool furiten)
        {
            available = true; waits = 0; furiten = false;
            if (frame.Observation.MyDrawnTileId.HasValue) return false;
            var events = frame.History.Events;
            int call = -1;
            for (int i = events.Count - 1; i >= 0; i--)
            {
                var e = events[i];
                if (e.Seat != frame.Observation.Seat) continue;
                if (e.Kind == VisibleEventKind.Chi || e.Kind == VisibleEventKind.Pon) { call = i; break; }
                if (e.Kind == VisibleEventKind.Discard || e.Kind == VisibleEventKind.Draw ||
                    e.Kind == VisibleEventKind.DealerDraw || e.Kind == VisibleEventKind.RinshanDraw ||
                    e.Kind == VisibleEventKind.ClosedKan || e.Kind == VisibleEventKind.OpenKan ||
                    e.Kind == VisibleEventKind.AddedKan || e.Kind == VisibleEventKind.PrivateHandDelta) return false;
            }
            if (call < 0) return false;
            int reset = 0;
            for (int i = call - 1; i >= 0; i--)
            {
                var e = events[i];
                if (e.Seat != frame.Observation.Seat) continue;
                if (e.Kind == VisibleEventKind.PrivateHandDelta) { available = false; return true; }
                if (e.Kind == VisibleEventKind.Discard || e.Kind == VisibleEventKind.ClosedKan ||
                    e.Kind == VisibleEventKind.OpenKan || e.Kind == VisibleEventKind.AddedKan) { reset = i; break; }
            }
            var oldHand = new HashSet<TileId>(frame.Observation.MyHandTileIds);
            for (int j = 1; j < events[call].Tiles.Count; j++) oldHand.Add(events[call].Tiles[j]);
            var counts = new int[34];
            foreach (var tile in oldHand) counts[ModelTileMapping.FromTile(tile)]++;
            int oldMelds = frame.Observation.MyMelds.Count - 1;
            if (oldMelds < 0 || oldHand.Count != 13 - 3 * oldMelds) { available = false; return true; }
            if (ModelDistance(counts, oldMelds, token) != 0) return true;
            var seen = new HashSet<TileId>(oldHand);
            for (int i = 0; i <= reset; i++)
            {
                var e = events[i];
                if (e.Kind == VisibleEventKind.Discard || e.Kind == VisibleEventKind.DoraRevealed ||
                    e.Kind == VisibleEventKind.Chi || e.Kind == VisibleEventKind.Pon ||
                    e.Kind == VisibleEventKind.OpenKan || e.Kind == VisibleEventKind.ClosedKan ||
                    e.Kind == VisibleEventKind.AddedKan || e.Kind == VisibleEventKind.ChankanWindow)
                    foreach (var tile in e.Tiles) seen.Add(tile);
            }
            // The initial indicator is part of the opening state even though
            // our projection carries it as a separate public event.
            if (reset == 0)
                for (int i = 1; i < call; i++)
                    if (events[i].Kind == VisibleEventKind.DoraRevealed)
                    { seen.Add(events[i].Tiles[0]); break; }
            var visible = new int[34];
            foreach (var tile in seen) visible[ModelTileMapping.FromTile(tile)]++;
            ulong structural = 0;
            for (int t = 0; t < 34; t++)
            {
                token.ThrowIfCancellationRequested();
                if (counts[t] == 4) continue;
                counts[t]++;
                if (ModelDistance(counts, oldMelds, token) == -1)
                {
                    structural |= 1UL << t;
                    if (visible[t] < 4) waits |= 1UL << t;
                }
                counts[t]--;
            }
            for (int i = 0; i < call; i++)
            {
                var e = events[i];
                if (e.Kind == VisibleEventKind.Discard && e.Seat == frame.Observation.Seat &&
                    (structural & (1UL << ModelTileMapping.FromTile(e.Tiles[0]))) != 0) furiten = true;
                if (i > reset && e.Seat != frame.Observation.Seat &&
                    (e.Kind == VisibleEventKind.Discard || e.Kind == VisibleEventKind.ChankanWindow) &&
                    (waits & (1UL << ModelTileMapping.FromTile(e.Tiles[0]))) != 0) furiten = true;
            }
            return true;
        }
        // This derives only facts available from the projected event stream. The
        // current waits are stable since the most recent own hand-changing event;
        // after riichi they remain stable until the end of the round.
        internal static bool ComputeNativeFuriten(SeatFrame frame, CancellationToken token)
        {
            var o = frame.Observation;
            var shape = new HandAnalyzer.ModelShape(frame, token);
            int drawn = o.MyDrawnTileId.HasValue ? ModelTileMapping.FromTile(o.MyDrawnTileId.Value) : -1;
            if (shape.AfterCut(drawn) != 0) return false;
            ulong waits = shape.Waits(drawn);
            var events = frame.History.Events;
            int reset = 0;
            bool accepted = false;
            for (int i = 0; i < events.Count; i++)
            {
                var e = events[i];
                if (e.Seat != o.Seat) continue;
                if (e.Kind == VisibleEventKind.Discard && (waits & (1UL << ModelTileMapping.FromTile(e.Tiles[0]))) != 0)
                    return true;
                if (e.Kind == VisibleEventKind.RiichiAccepted) accepted = true;
                if (!accepted && (e.Kind == VisibleEventKind.Discard || e.Kind == VisibleEventKind.Chi ||
                    e.Kind == VisibleEventKind.Pon || e.Kind == VisibleEventKind.OpenKan ||
                    e.Kind == VisibleEventKind.ClosedKan || e.Kind == VisibleEventKind.AddedKan ||
                    e.Kind == VisibleEventKind.PrivateHandDelta)) reset = i;
            }
            for (int i = reset + 1; i < events.Count; i++)
            {
                token.ThrowIfCancellationRequested();
                var e = events[i];
                if (e.Seat == o.Seat || (e.Kind != VisibleEventKind.Discard && e.Kind != VisibleEventKind.ChankanWindow)) continue;
                if ((waits & (1UL << ModelTileMapping.FromTile(e.Tiles[0]))) == 0) continue;
                if (i + 1 < events.Count) return true;
                // No-yaku waits become furiten immediately; otherwise the next
                // event is needed to establish that the ron was passed.
                if (e.Kind == VisibleEventKind.Discard && !accepted && o.RemainingWallCount != 0 &&
                    !HasNativeRonYaku(frame, e.Tiles[0])) return true;
            }
            return false;
        }
    }
}
