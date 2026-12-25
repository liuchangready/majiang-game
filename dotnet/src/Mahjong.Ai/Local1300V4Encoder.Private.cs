using System;
using System.Collections.Generic;
using System.Threading;
using Mahjong.Domain;

namespace Mahjong.Ai
{
    public static partial class Local1300V4Encoder
    {
        // Construct a diagnostic-only equivalent history. Never change the host observation.
        internal static SeatFrame PrepareNativeFrame(SeatFrame frame, CancellationToken token)
        {
            if (frame == null) throw new ArgumentNullException(nameof(frame));
            token.ThrowIfCancellationRequested();
            frame = DeferPendingIndicators(frame);
            var history = frame.History;
            bool changed = false;
            foreach (var entry in history.Events)
            {
                token.ThrowIfCancellationRequested();
                if (entry.Kind == VisibleEventKind.PrivateHandDelta) { changed = true; break; }
            }
            if (!changed) return frame;
            var events = new List<VisibleEvent>(history.Events);
            int seat = frame.Observation.Seat;
            ValidatePrivatePhysicalHistory(events, seat, token);
            for (int i = 0; i < events.Count; i++)
            {
                token.ThrowIfCancellationRequested();
                var delta = events[i];
                if (delta.Kind != VisibleEventKind.PrivateHandDelta) continue;
                var removed = delta.Tiles[0]; var added = delta.Tiles[1];
                int reset = 0;
                for (int j = 0; j < i; j++)
                {
                    var e = events[j];
                    if (e.Seat == seat && (e.Kind == VisibleEventKind.RiichiDeclared || e.Kind == VisibleEventKind.RiichiAccepted))
                        throw new NotSupportedException("Private hand change after riichi is not reconstructible.");
                    if (e.Seat == seat && (e.Kind == VisibleEventKind.Discard || e.Kind == VisibleEventKind.Chi || e.Kind == VisibleEventKind.Pon || e.Kind == VisibleEventKind.OpenKan || e.Kind == VisibleEventKind.ClosedKan || e.Kind == VisibleEventKind.AddedKan)) reset = j;
                    // A public tile cannot be silently returned to a concealed hand.
                    if (IsPublicTileEvent(e.Kind))
                        foreach (var tile in e.Tiles)
                            if (tile == added) throw new NotSupportedException("Private replacement conflicts with a public physical tile.");
                }
                // Native post-call rows retain the pre-call waits. Rewriting a
                // concealed tile after the call cannot preserve those rows.
                for (int j = i - 1; j >= 0; j--)
                {
                    var e = events[j]; if (e.Seat != seat) continue;
                    if (e.Kind == VisibleEventKind.Chi || e.Kind == VisibleEventKind.Pon)
                        throw new NotSupportedException("Private change after a call cannot preserve the earlier waits.");
                    if (e.Kind == VisibleEventKind.Discard || e.Kind == VisibleEventKind.Draw || e.Kind == VisibleEventKind.DealerDraw || e.Kind == VisibleEventKind.RinshanDraw || e.Kind == VisibleEventKind.Start || e.Kind == VisibleEventKind.OpenKan || e.Kind == VisibleEventKind.ClosedKan || e.Kind == VisibleEventKind.AddedKan) break;
                }
                bool missedBoundary = false;
                for (int j = reset + 1; j < i; j++)
                    if (events[j].Seat != seat && (events[j].Kind == VisibleEventKind.Discard || events[j].Kind == VisibleEventKind.ChankanWindow)) missedBoundary = true;
                if (missedBoundary && !PrivateWaitsUnaffected(events, reset, i, seat, removed, added, token))
                    throw new NotSupportedException("Private change would erase a possible missed-win boundary.");
                int origin = -1, position = -1;
                for (int j = i - 1; j >= 0 && origin < 0; j--)
                {
                    var e = events[j];
                    if (e.Seat != seat) continue;
                    if (e.Kind != VisibleEventKind.Start && e.Kind != VisibleEventKind.Draw && e.Kind != VisibleEventKind.DealerDraw && e.Kind != VisibleEventKind.RinshanDraw) continue;
                    for (int k = 0; k < e.Tiles.Count; k++) if (e.Tiles[k] == removed) { origin = j; position = k; break; }
                }
                if (origin < 0) throw new NotSupportedException("Private replacement has no reconstructible origin.");
                // The substituted tile must not already appear in an earlier own hand history.
                for (int j = 0; j < i; j++)
                {
                    var e = events[j];
                    if (e.Seat != seat || (e.Kind != VisibleEventKind.Start && e.Kind != VisibleEventKind.Draw && e.Kind != VisibleEventKind.DealerDraw && e.Kind != VisibleEventKind.RinshanDraw)) continue;
                    foreach (var tile in e.Tiles) if (tile == added)
                        throw new NotSupportedException("Private replacement has an ambiguous earlier physical origin.");
                }
                var old = events[origin];
                var tiles = new List<TileId>(old.Tiles); tiles[position] = added;
                events[origin] = new VisibleEvent(old.Kind, old.Seat, tiles, old.SourceSeat, old.Tsumogiri);
                events.RemoveAt(i--);
            }
            ValidatePrivatePhysicalHistory(events, seat, token);
            var corrected = new VisibleHistory(history.SessionId, history.DecisionKey, history.ControlEpoch,
                history.StateVersion, history.DeadlineMillis, history.Phase, history.StartingScores,
                history.StartingRiichiSticks, events);
            return new SeatFrame(frame.Observation, corrected);
        }

        // Balance25 queues kan indicators until the next action event. During
        // the response to that discard, only the model copy omits the suffix.
        private static SeatFrame DeferPendingIndicators(SeatFrame frame)
        {
            var o = frame.Observation;
            var h = frame.History;
            int end = h.Events.Count;
            if (o.Phase != RoundPhase.ResponseWindow || h.Events[end - 1].Kind != VisibleEventKind.DoraRevealed)
                return frame;
            var indicators = new List<TileId>(o.VisibleDoraIndicators);
            while (end > 0 && h.Events[end - 1].Kind == VisibleEventKind.DoraRevealed)
            {
                var marker = h.Events[--end].Tiles[0];
                if (indicators.Count < 2 || indicators[indicators.Count - 1] != marker)
                    throw new InvalidOperationException("Mismatched delayed indicator.");
                indicators.RemoveAt(indicators.Count - 1);
            }
            if (end == 0 || h.Events[end - 1].Kind != VisibleEventKind.Discard)
                throw new NotSupportedException("Delayed indicator without response discard.");
            var visible = new AiObservation(o.SessionId, o.DecisionKey, o.ControlEpoch, o.StateVersion,
                o.DecisionDeadlineMillis, o.Phase, o.DealerSeat, o.RoundWind, o.RoundNumber, o.HonbaSticks,
                o.RiichiSticks, o.RemainingWallCount, o.MyHandTileIds, o.MyDrawnTileId, o.MyMelds,
                o.VisibleMelds, o.VisibleDiscards, indicators, o.Scores, o.LegalActions, o.BasicContext);
            var history = new VisibleHistory(h.SessionId, h.DecisionKey, h.ControlEpoch, h.StateVersion,
                h.DeadlineMillis, h.Phase, h.StartingScores, h.StartingRiichiSticks,
                new List<VisibleEvent>(h.Events).GetRange(0, end));
            return new SeatFrame(visible, history);
        }

        private static bool PrivateWaitsUnaffected(List<VisibleEvent> events, int reset, int end, int seat,
            TileId removed, TileId added, CancellationToken token)
        {
            var hand = new HashSet<TileId>(); TileId? drawn = null; int melds = 0;
            for (int i = 0; i < end; i++)
            {
                token.ThrowIfCancellationRequested();
                var e = events[i]; if (e.Seat != seat) continue;
                switch (e.Kind)
                {
                    case VisibleEventKind.Start: foreach (var t in e.Tiles) hand.Add(t); break;
                    case VisibleEventKind.Draw: case VisibleEventKind.DealerDraw: case VisibleEventKind.RinshanDraw:
                        hand.Add(e.Tiles[0]); drawn = e.Tiles[0]; break;
                    case VisibleEventKind.Discard: case VisibleEventKind.AddedKan:
                        hand.Remove(e.Tiles[0]); drawn = null; break;
                    case VisibleEventKind.Chi: case VisibleEventKind.Pon: case VisibleEventKind.OpenKan:
                        for (int k = 1; k < e.Tiles.Count; k++) hand.Remove(e.Tiles[k]);
                        melds++; drawn = null; break;
                    case VisibleEventKind.ClosedKan:
                        foreach (var t in e.Tiles) hand.Remove(t);
                        melds++; drawn = null; break;
                }
            }
            if (drawn == removed) return true;
            if (!hand.Contains(removed) || hand.Contains(added)) return false;
            if (drawn.HasValue) hand.Remove(drawn.Value);
            var before = new int[34]; foreach (var t in hand) before[ModelTileMapping.FromTile(t)]++;
            if (CouldHavePassedWin()) return false;
            before[ModelTileMapping.FromTile(removed)]--;
            before[ModelTileMapping.FromTile(added)]++;
            return !CouldHavePassedWin();

            // Only a tile actually offered in this cycle can introduce or
            // erase a missed win. Test both hands before rewriting the source.
            bool CouldHavePassedWin()
            {
                if (ModelDistance(before, melds, token) != 0) return false;
                for (int j = reset + 1; j < end; j++)
                {
                    var e = events[j];
                    if (e.Seat == seat || (e.Kind != VisibleEventKind.Discard &&
                        e.Kind != VisibleEventKind.ChankanWindow)) continue;
                    int type = ModelTileMapping.FromTile(e.Tiles[0]);
                    if (before[type] >= 4) continue;
                    before[type]++;
                    int distance = ModelDistance(before, melds, token);
                    before[type]--;
                    if (distance == -1) return true;
                }
                return false;
            }
        }
        private static bool IsPublicTileEvent(VisibleEventKind kind) =>
            kind == VisibleEventKind.Discard || kind == VisibleEventKind.Chi || kind == VisibleEventKind.Pon ||
            kind == VisibleEventKind.OpenKan || kind == VisibleEventKind.ClosedKan || kind == VisibleEventKind.AddedKan ||
            kind == VisibleEventKind.ChankanWindow || kind == VisibleEventKind.DoraRevealed;

        private static void ValidatePrivatePhysicalHistory(List<VisibleEvent> events, int seat, CancellationToken token)
        {
            var hand = new HashSet<TileId>(); var exposed = new HashSet<TileId>();
            foreach (var e in events)
            {
                token.ThrowIfCancellationRequested();
                bool own = e.Seat == seat;
                if (own && (e.Kind == VisibleEventKind.Start || e.Kind == VisibleEventKind.Draw || e.Kind == VisibleEventKind.DealerDraw || e.Kind == VisibleEventKind.RinshanDraw))
                    foreach (var tile in e.Tiles)
                        if (exposed.Contains(tile) || !hand.Add(tile)) throw new NotSupportedException("Private history has a physical tile collision.");
                if (own && (e.Kind == VisibleEventKind.Discard || e.Kind == VisibleEventKind.AddedKan)) hand.Remove(e.Tiles[0]);
                if (own && (e.Kind == VisibleEventKind.Chi || e.Kind == VisibleEventKind.Pon || e.Kind == VisibleEventKind.OpenKan))
                    for (int k = 1; k < e.Tiles.Count; k++) hand.Remove(e.Tiles[k]);
                if (own && e.Kind == VisibleEventKind.ClosedKan) foreach (var tile in e.Tiles) hand.Remove(tile);
                if (own && e.Kind == VisibleEventKind.PrivateHandDelta)
                {
                    if (!hand.Remove(e.Tiles[0]) || exposed.Contains(e.Tiles[1]) || !hand.Add(e.Tiles[1]))
                        throw new NotSupportedException("Private replacement has a physical tile collision.");
                }
                if (!IsPublicTileEvent(e.Kind)) continue;
                foreach (var tile in e.Tiles)
                {
                    if (hand.Contains(tile)) throw new NotSupportedException("Public tile conflicts with the concealed hand.");
                    // Claimed discards and chankan/added-kan refer to an existing public entity.
                    if (!exposed.Add(tile) && (e.Kind == VisibleEventKind.Discard || e.Kind == VisibleEventKind.DoraRevealed))
                        throw new NotSupportedException("Physical tile was exposed twice.");
                }
            }
        }
    }
}
