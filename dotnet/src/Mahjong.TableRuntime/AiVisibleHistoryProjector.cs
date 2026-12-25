using System;
using System.Collections.Generic;
using System.Linq;
using Mahjong.Ai;
using Mahjong.Domain;

namespace Mahjong.TableRuntime
{
    /// <summary>Runs only inside the table actor. Full states never leave this method.</summary>
    internal static class AiVisibleHistoryProjector
    {
        internal static TableAiSeatFrameResult Project(RoundStateMachine current, AiObservation observation, TileId? storedDraw = null)
        {
            var chain = new List<RoundStateMachine>();
            for (RoundStateMachine? state = current; state != null; state = state.ParentState) chain.Add(state);
            chain.Reverse();
            bool recovered = chain[0].Version != 0;
            if (recovered && !storedDraw.HasValue) return Reject("HISTORY_UNAVAILABLE");
            int opening = chain[0].Tiles.CountAt(TileZone.Hand) == 0 ? 1 : 0;
            if (opening >= chain.Count) return Reject("HISTORY_UNAVAILABLE");
            if (opening == 1 && (chain[1].Events.Count < 2 ||
                chain[1].Events[0].Type != RoundEventType.RoundStarted ||
                chain[1].Events[1].Type != RoundEventType.TilesDealt)) return Reject("HISTORY_UNAVAILABLE");
            RoundStateMachine start = chain[opening];
            TileId initialDraw;
            List<TileId> hand;
            if (recovered)
            {
                initialDraw = storedDraw!.Value;
                if (!TryRecoverHand(start, observation.Seat, initialDraw, out hand)) return Reject("HISTORY_UNAVAILABLE");
            }
            else
            {
                if (!start.Tiles.DrawnTile.HasValue || start.Tiles.DrawnTile.Value.Source != DrawSource.DealExtra ||
                    start.Tiles.DoraIndicators.Count != 1 || start.Tiles.DrawnTile.Value.Seat != start.DealerSeat || start.Melds.Count != 0 ||
                    start.Tiles.CountAt(TileZone.Discard) != 0) return Reject("HISTORY_UNAVAILABLE");
                initialDraw = start.Tiles.DrawnTile.Value.Tile;
                hand = new List<TileId>(start.Tiles.TilesInZone(TileZone.Hand, observation.Seat));
                if (observation.Seat == start.DealerSeat && !hand.Remove(initialDraw)) return Reject("HAND_MISMATCH");
                if (hand.Count != 13) return Reject("HISTORY_UNAVAILABLE");
            }
            var events = new List<VisibleEvent> {
                new VisibleEvent(VisibleEventKind.Start, observation.Seat, hand),
                new VisibleEvent(VisibleEventKind.DoraRevealed, -1, new[] { start.Tiles.DoraIndicators[0] }),
                new VisibleEvent(VisibleEventKind.DealerDraw, start.DealerSeat,
                    observation.Seat == start.DealerSeat ? new[] { initialDraw } : Array.Empty<TileId>()) };
            TileId? lastDraw = initialDraw;
            int lastDrawSeat = start.DealerSeat;
            int? pendingRiichi = null;
            for (int i = recovered ? opening : opening + 1; i < chain.Count; i++)
            {
                bool prefix = i == opening;
                RoundStateMachine before = prefix ? start : chain[i - 1], after = chain[i];
                int firstEvent = prefix ? 0 : before.Events.Count;
                if (!prefix && (after.Version != before.Version + 1 || after.Events.Count < firstEvent))
                    return Reject("HISTORY_UNAVAILABLE");
                bool ron = false;
                for (int j = firstEvent; j < after.Events.Count; j++)
                    if (after.Events[j].Type == RoundEventType.RonWin) ron = true;
                if (pendingRiichi.HasValue && before.Window != null && after.Window == null)
                {
                    if (!ron) events.Add(new VisibleEvent(VisibleEventKind.RiichiAccepted, pendingRiichi.Value, Array.Empty<TileId>()));
                    pendingRiichi = null;
                }
                for (int j = firstEvent; j < after.Events.Count; j++)
                {
                    RoundEvent e = after.Events[j];
                    // A restored checkpoint combines multiple transitions. Resolve each pending
                    // declaration before the next draw or call, even if a later window is open.
                    if (prefix && pendingRiichi.HasValue && (e.Type == RoundEventType.TileDrawn ||
                        e.Type == RoundEventType.ChiDeclared || e.Type == RoundEventType.PonDeclared ||
                        e.Type == RoundEventType.KanDeclared))
                    {
                        events.Add(new VisibleEvent(VisibleEventKind.RiichiAccepted, pendingRiichi.Value, Array.Empty<TileId>()));
                        pendingRiichi = null;
                    }
                    switch (e.Type)
                    {
                        case RoundEventType.TileDrawn:
                        case RoundEventType.RinshanDrawn:
                            if (!e.Tile.HasValue) return Reject("HISTORY_UNAVAILABLE");
                            if (pendingRiichi.HasValue && after.Window == null)
                            {
                                events.Add(new VisibleEvent(VisibleEventKind.RiichiAccepted, pendingRiichi.Value, Array.Empty<TileId>()));
                                pendingRiichi = null;
                            }
                            events.Add(new VisibleEvent(e.Type == RoundEventType.TileDrawn ? VisibleEventKind.Draw : VisibleEventKind.RinshanDraw,
                                e.Seat, e.Seat == observation.Seat ? new[] { e.Tile.Value } : Array.Empty<TileId>()));
                            lastDraw = e.Tile; lastDrawSeat = e.Seat;
                            break;
                        case RoundEventType.TileDiscarded:
                            if (!e.Tile.HasValue) return Reject("HISTORY_UNAVAILABLE");
                            events.Add(new VisibleEvent(VisibleEventKind.Discard, e.Seat, new[] { e.Tile.Value },
                                tsumogiri: lastDraw.HasValue && lastDrawSeat == e.Seat ? lastDraw.Value == e.Tile.Value : (bool?)null));
                            lastDraw = null; lastDrawSeat = -1;
                            break;
                        case RoundEventType.DoraRevealed:
                            if (!e.Tile.HasValue) return Reject("HISTORY_UNAVAILABLE");
                            events.Add(new VisibleEvent(VisibleEventKind.DoraRevealed, -1, new[] { e.Tile.Value }));
                            break;
                        case RoundEventType.RiichiDeclared:
                            events.Add(new VisibleEvent(VisibleEventKind.RiichiDeclared, e.Seat, Array.Empty<TileId>()));
                            pendingRiichi = e.Seat;
                            break;
                        case RoundEventType.ChankanWindowOpened:
                            if (!e.Tile.HasValue) return Reject("HISTORY_UNAVAILABLE");
                            events.Add(new VisibleEvent(VisibleEventKind.ChankanWindow, e.Seat, new[] { e.Tile.Value }));
                            break;
                        case RoundEventType.ChiDeclared:
                        case RoundEventType.PonDeclared:
                        case RoundEventType.KanDeclared:
                            if (!AppendMeld(events, after, e)) return Reject("HISTORY_UNAVAILABLE");
                            lastDraw = null; lastDrawSeat = -1;
                            break;
                        case RoundEventType.CheatApplied:
                            if (prefix) break; // only non-moving markers survived TryRecoverHand
                            if (!ApplyCheat(events, before, after, e, observation.Seat, ref lastDraw, ref lastDrawSeat))
                                return Reject("HISTORY_UNSUPPORTED");
                            break;
                        case RoundEventType.ResponseWindowOpened:
                        case RoundEventType.ResponseClaimed:
                            break;
                        default:
                            return Reject("HISTORY_UNSUPPORTED");
                    }
                }
                if (pendingRiichi.HasValue && after.Window == null)
                {
                    if (!ron) events.Add(new VisibleEvent(VisibleEventKind.RiichiAccepted, pendingRiichi.Value, Array.Empty<TileId>()));
                    pendingRiichi = null;
                }
            }
            try
            {
                var history = new VisibleHistory(observation.SessionId, observation.DecisionKey,
                    observation.ControlEpoch, observation.StateVersion, observation.DecisionDeadlineMillis,
                    observation.Phase, current.Spec.Scores, current.Spec.RiichiSticks, events);
                return new TableAiSeatFrameResult(TableAiObservationStatus.Captured, string.Empty, new SeatFrame(observation, history));
            }
            catch (ArgumentException) { return Reject("HAND_MISMATCH"); }
        }

        // Recover the opening from a checkpoint only when every physical movement is accounted
        // for. The original dealer draw comes from the same save, never a guessed hand tile.
        private static bool TryRecoverHand(RoundStateMachine state, int viewer, TileId draw, out List<TileId> hand)
        {
            hand = new List<TileId>();
            if (state.Tiles.DoraIndicators.Count == 0 || state.Events.Count == 0) return false;
            var held = Enumerable.Range(0, 4)
                .Select(seat => new HashSet<TileId>(state.Tiles.TilesInZone(TileZone.Hand, seat))).ToArray();
            foreach (var e in state.Events)
            {
                if (e.Type == RoundEventType.CheatApplied && e.Detail != "SubmitTileMark:OK" &&
                    e.Detail != "SubmitSleeveBloom:OK" && e.Detail != "SubmitSleeveBloomOffTurn:OK" &&
                    e.Detail != "SubmitSleeveBloomOffTurnChoice:OK" && e.Detail != "SubmitBeamSwap:OK" &&
                    e.Detail != "ArmDrawCheat:OK") return false;
                if (e.Type == RoundEventType.TileDiscarded &&
                    (!e.Tile.HasValue || (uint)e.Seat >= 4 || !held[e.Seat].Add(e.Tile.Value))) return false;
            }
            foreach (var meld in state.Melds)
                foreach (var tile in meld.Tiles)
                    if ((meld.Kind == RoundMeldKind.ClosedKan || tile != meld.CalledTile) && !held[meld.Seat].Add(tile))
                        return false;
            foreach (var e in state.Events)
                if ((e.Type == RoundEventType.TileDrawn || e.Type == RoundEventType.RinshanDrawn) &&
                    (!e.Tile.HasValue || (uint)e.Seat >= 4 || !held[e.Seat].Remove(e.Tile.Value))) return false;
            if (!held[state.DealerSeat].Remove(draw) || held.Any(h => h.Count != 13 || h.Contains(draw)) ||
                held.SelectMany(h => h).Distinct().Count() != 52) return false;
            hand.AddRange(held[viewer].OrderBy(tile => tile.Value));
            return true;
        }

        private static bool ApplyCheat(List<VisibleEvent> events, RoundStateMachine before,
            RoundStateMachine after, RoundEvent marker, int viewer, ref TileId? lastDraw, ref int lastDrawSeat)
        {
            var oldHand = new HashSet<TileId>(before.Tiles.TilesInZone(TileZone.Hand, viewer));
            var newHand = new HashSet<TileId>(after.Tiles.TilesInZone(TileZone.Hand, viewer));
            var removed = new HashSet<TileId>(oldHand); removed.ExceptWith(newHand);
            var added = new HashSet<TileId>(newHand); added.ExceptWith(oldHand);
            if (removed.Count != added.Count || removed.Count > 1) return false;
            if (removed.Count == 1)
            {
                if (marker.Seat != viewer) return false;
                TileId oldTile = default, newTile = default;
                foreach (TileId tile in removed) oldTile = tile;
                foreach (TileId tile in added) newTile = tile;
                if (marker.Detail == "SubmitSleeveBloomChoice:OK")
                {
                    if (lastDrawSeat != viewer || lastDraw != oldTile || !after.Tiles.DrawnTile.HasValue ||
                        after.Tiles.DrawnTile.Value.Seat != viewer || after.Tiles.DrawnTile.Value.Tile != newTile)
                        return false;
                    bool replaced = false;
                    for (int i = events.Count - 1; i >= 0; i--)
                    {
                        VisibleEvent item = events[i];
                        if (item.Seat == viewer && (item.Kind == VisibleEventKind.Draw ||
                            item.Kind == VisibleEventKind.DealerDraw || item.Kind == VisibleEventKind.RinshanDraw))
                        {
                            if (item.Tiles.Count != 1 || item.Tiles[0] != oldTile) return false;
                            events[i] = new VisibleEvent(item.Kind, viewer, new[] { newTile });
                            replaced = true; break;
                        }
                    }
                    if (!replaced) return false;
                }
                else if (marker.Detail == "SubmitBeamSwapChoice:OK")
                {
                    if (lastDrawSeat == viewer && lastDraw == oldTile) return false;
                    events.Add(new VisibleEvent(VisibleEventKind.PrivateHandDelta, viewer, new[] { oldTile, newTile }));
                }
                else return false;
            }
            // Other seats' replacements remain private, but their effective draw must still
            // be used when determining a later public tsumogiri flag.
            if (after.Tiles.DrawnTile.HasValue)
            {
                lastDraw = after.Tiles.DrawnTile.Value.Tile;
                lastDrawSeat = after.Tiles.DrawnTile.Value.Seat;
            }
            else { lastDraw = null; lastDrawSeat = -1; }
            return true;
        }

        private static bool AppendMeld(List<VisibleEvent> events, RoundStateMachine state, RoundEvent e)
        {
            if (!e.Tile.HasValue) return false;
            TileId key = e.Tile.Value;
            var meld = state.Melds.LastOrDefault(m => m.Seat == e.Seat &&
                (e.Type == RoundEventType.KanDeclared ? m.Tiles.Contains(key) : m.CalledTile == key));
            if (meld == null) return false;
            if (e.Type == RoundEventType.PonDeclared && meld.Kind == RoundMeldKind.AddedKan)
            {
                var upgrade = state.Events.FirstOrDefault(x => x.Type == RoundEventType.KanDeclared &&
                    x.Ordinal > e.Ordinal && x.Seat == e.Seat && x.Tile.HasValue && meld.Tiles.Contains(x.Tile.Value));
                if (upgrade?.Tile == null || upgrade.Tile.Value == key) return false;
                meld = new RoundMeld(RoundMeldKind.Pon, meld.Seat, meld.FromSeat, key,
                    meld.Tiles.Where(t => t != upgrade.Tile.Value).ToArray());
            }
            VisibleEventKind kind;
            switch (meld.Kind)
            {
                case RoundMeldKind.Chi: kind = VisibleEventKind.Chi; break;
                case RoundMeldKind.Pon: kind = VisibleEventKind.Pon; break;
                case RoundMeldKind.OpenKan: kind = VisibleEventKind.OpenKan; break;
                case RoundMeldKind.ClosedKan: kind = VisibleEventKind.ClosedKan; break;
                case RoundMeldKind.AddedKan:
                    if (!e.Tile.HasValue) return false;
                    events.Add(new VisibleEvent(VisibleEventKind.AddedKan, e.Seat, new[] { e.Tile.Value }));
                    return true;
                default: return false;
            }
            var tiles = new List<TileId>();
            if (meld.Kind != RoundMeldKind.ClosedKan) tiles.Add(meld.CalledTile);
            foreach (TileId tile in meld.Tiles)
                if (meld.Kind == RoundMeldKind.ClosedKan || tile != meld.CalledTile) tiles.Add(tile);
            events.Add(new VisibleEvent(kind, e.Seat, tiles,
                meld.Kind == RoundMeldKind.ClosedKan ? (int?)null : meld.FromSeat));
            return true;
        }

        private static TableAiSeatFrameResult Reject(string reason) =>
            new TableAiSeatFrameResult(TableAiObservationStatus.Rejected, reason, null);
    }
}
