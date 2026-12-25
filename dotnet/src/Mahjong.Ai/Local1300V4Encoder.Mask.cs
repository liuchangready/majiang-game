using System;
using System.Collections.Generic;
using System.Threading;
using Mahjong.Domain;
using Mahjong.Domain.Rules;

namespace Mahjong.Ai
{
    public static partial class Local1300V4Encoder
    {
        /// <summary>Diagnostic native mask. Unsupported histories fail closed; it never grants host actions.</summary>
        public static IReadOnlyList<bool> DiagnoseNativeMask(SeatFrame frame, EncoderStage stage, CancellationToken cancellationToken = default)
            => Array.AsReadOnly(BuildNativeMask(PrepareNativeFrame(frame, cancellationToken), stage, null, null, cancellationToken));

        internal static bool[] BuildNativeMask(SeatFrame frame, EncoderStage stage, bool[]? closedKanTypes, bool[]? addedKanTypes, CancellationToken cancellationToken)
        {
            if (frame == null) throw new ArgumentNullException(nameof(frame));
            if (!Enum.IsDefined(typeof(EncoderStage), stage)) throw new ArgumentOutOfRangeException(nameof(stage));
            if (closedKanTypes != null && closedKanTypes.Length != 34) throw new ArgumentException("Expected 34 kan types.", nameof(closedKanTypes));
            if (addedKanTypes != null && addedKanTypes.Length != 34) throw new ArgumentException("Expected 34 kan types.", nameof(addedKanTypes));
            cancellationToken.ThrowIfCancellationRequested();
            var o = frame.Observation;
            var events = frame.History.Events;
            foreach (var e in events)
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (e.Kind == VisibleEventKind.PrivateHandDelta)
                    throw new NotSupportedException("Native mask: private hand changes are not calibrated.");
            }
            var last = events[events.Count - 1];
            if (!o.MyDrawnTileId.HasValue && last.Seat == o.Seat && (last.Kind == VisibleEventKind.Chi || last.Kind == VisibleEventKind.Pon))
                return BuildPostCallMask(frame, stage, closedKanTypes, addedKanTypes);
            if (!o.MyDrawnTileId.HasValue && last.Seat != o.Seat && (last.Kind == VisibleEventKind.Discard || last.Kind == VisibleEventKind.ChankanWindow))
                return BuildResponseMask(frame, stage, closedKanTypes, addedKanTypes, cancellationToken);
            if (!o.MyDrawnTileId.HasValue && last.Seat != o.Seat && (last.Kind == VisibleEventKind.Draw || last.Kind == VisibleEventKind.DealerDraw || last.Kind == VisibleEventKind.RinshanDraw))
            {
                if (closedKanTypes != null) Array.Clear(closedKanTypes, 0, 34);
                if (addedKanTypes != null) Array.Clear(addedKanTypes, 0, 34);
                return new bool[46];
            }
            if (!o.MyDrawnTileId.HasValue || last.Seat != o.Seat ||
                (last.Kind != VisibleEventKind.Draw && last.Kind != VisibleEventKind.DealerDraw && last.Kind != VisibleEventKind.RinshanDraw))
                throw new NotSupportedException("Native mask: unsupported event at the decision boundary.");
            bool accepted = false, declared = false, firstTurn = true;
            foreach (var e in events)
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (e.Seat == o.Seat && e.Kind == VisibleEventKind.RiichiAccepted) accepted = true;
                if (e.Seat == o.Seat && e.Kind == VisibleEventKind.RiichiDeclared) declared = true;
                if ((e.Seat == o.Seat && e.Kind == VisibleEventKind.Discard) || e.Kind == VisibleEventKind.Chi || e.Kind == VisibleEventKind.Pon || e.Kind == VisibleEventKind.OpenKan || e.Kind == VisibleEventKind.ClosedKan || e.Kind == VisibleEventKind.AddedKan) firstTurn = false;
            }
            if (declared && !accepted) throw new NotSupportedException("Native mask: pending riichi declaration is not calibrated.");
            var shape = new HandAnalyzer.ModelShape(frame, cancellationToken);
            bool complete = shape.AfterCut(-1) < 0;
            int[] count = new int[34];
            foreach (var tile in o.MyHandTileIds) count[ModelTileMapping.FromTile(tile)]++;
            int kans = 0;
            foreach (var e in events) if (e.Kind == VisibleEventKind.OpenKan || e.Kind == VisibleEventKind.ClosedKan || e.Kind == VisibleEventKind.AddedKan) kans++;
            var closed = new bool[34]; var added = new bool[34];
            if (accepted && o.RemainingWallCount > 0 && kans < 4 && count[ModelTileMapping.FromTile(o.MyDrawnTileId.Value)] == 4 && CanKanAfterRiichi(frame, cancellationToken))
                closed[ModelTileMapping.FromTile(o.MyDrawnTileId.Value)] = true;
            if (stage != EncoderStage.Riichi && !accepted && o.RemainingWallCount > 0 && kans < 4)
            {
                for (int t = 0; t < 34; t++) closed[t] = count[t] == 4;
                foreach (var meld in CollectOwnMelds(frame))
                {
                    if (meld.Type != MeldType.Pon) continue;
                    int t = ModelTileMapping.FromTile(meld.CalledTile);
                    if (count[t] == 1) added[t] = true;
                }
            }
            bool menzen = true;
            foreach (var e in events) if (e.Seat == o.Seat && (e.Kind == VisibleEventKind.Chi || e.Kind == VisibleEventKind.Pon || e.Kind == VisibleEventKind.OpenKan || e.Kind == VisibleEventKind.AddedKan)) menzen = false;
            int drawType = ModelTileMapping.FromTile(o.MyDrawnTileId.Value);
            int before = shape.AfterCut(drawType);
            bool canRiichi = false;
            if (!accepted && menzen && o.RemainingWallCount >= 4 && o.Scores[o.Seat] >= 1000)
            {
                if (before == 0) canRiichi = true;
                else if (before == 1) for (int t = 0; t < 34; t++) if (count[t] != 0 && shape.AfterCut(t) == 0) { canRiichi = true; break; }
            }
            if (stage == EncoderStage.Riichi && !canRiichi) throw new InvalidOperationException("No native riichi stage.");
            var mask = new bool[46];
            if (stage == EncoderStage.Kan)
            {
                for (int t = 0; t < 34; t++) mask[t] = closed[t] || added[t];
            }
            else
            {
                foreach (var tile in o.MyHandTileIds)
                    if ((stage == EncoderStage.Normal && (!accepted || tile == o.MyDrawnTileId.Value)) || (stage == EncoderStage.Riichi && shape.AfterCut(ModelTileMapping.FromTile(tile)) == 0))
                        mask[ModelTileMapping.DiscardSlot(tile)] = true;
                if (stage == EncoderStage.Normal)
                {
                    mask[37] = canRiichi;
                    if (complete) mask[43] = accepted || firstTurn || last.Kind == VisibleEventKind.RinshanDraw || o.RemainingWallCount == 0 || HasNativeTsumoYaku(frame, o.MyDrawnTileId.Value);
                    for (int t = 0; t < 34; t++) mask[42] |= closed[t] || added[t];
                    if (firstTurn)
                    {
                        int terminals = 0;
                        for (int t = 0; t < 34; t++) if (count[t] > 0 && (t >= 27 || t % 9 == 0 || t % 9 == 8)) terminals++;
                        mask[44] = terminals >= 9;
                    }
                }
            }
            if (closedKanTypes != null) Array.Copy(closed, closedKanTypes, 34);
            if (addedKanTypes != null) Array.Copy(added, addedKanTypes, 34);
            return mask;
        }
        /// <summary>Model-side restriction for a complete chi/pon ordered with the public tile first.</summary>
        public static bool MayDiscardAfterCall(bool chi, IReadOnlyList<TileId> tiles, TileId tile)
        {
            if (tiles == null || tiles.Count != 3) throw new ArgumentException("Expected a complete call.", nameof(tiles));
            int called = ModelTileMapping.FromTile(tiles[0]);
            int type = ModelTileMapping.FromTile(tile);
            if (type == called || tiles[1] == tile || tiles[2] == tile) return false;
            if (!chi) return true;
            int a = ModelTileMapping.FromTile(tiles[1]), b = ModelTileMapping.FromTile(tiles[2]);
            if (called < Math.Min(a, b) && called % 9 < 6 && type == called + 3) return false;
            if (called > Math.Max(a, b) && called % 9 > 2 && type == called - 3) return false;
            return true;
        }

        private static bool[] BuildPostCallMask(SeatFrame frame, EncoderStage stage, bool[]? closedKanTypes, bool[]? addedKanTypes)
        {
            if (stage == EncoderStage.Riichi) throw new InvalidOperationException("No riichi after a call.");
            var result = new bool[46];
            var e = frame.History.Events[frame.History.Events.Count - 1];
            if (stage == EncoderStage.Normal)
                foreach (var tile in frame.Observation.MyHandTileIds)
                    if (MayDiscardAfterCall(e.Kind == VisibleEventKind.Chi, e.Tiles, tile))
                        result[ModelTileMapping.DiscardSlot(tile)] = true;
            if (closedKanTypes != null) Array.Clear(closedKanTypes, 0, 34);
            if (addedKanTypes != null) Array.Clear(addedKanTypes, 0, 34);
            return result;
        }
        internal static bool HasNativeRonYaku(SeatFrame frame, TileId tile)
        {
            var o = frame.Observation;
            var hand = new PlayerHand(o.MyHandTileIds, CollectOwnMelds(frame), tile);
            var context = new WinContext(tile, false, hand.IsClosed, 1 + ModelTileMapping.RelativeSeat(o.DealerSeat, o.Seat), o.RoundWind);
            var result = YakuEvaluator.Evaluate(hand, context);
            return result.IsYakuman || result.TotalHan > 0;
        }
        private static bool HasNativeTsumoYaku(SeatFrame frame, TileId tile)
        {
            var o = frame.Observation; var closed = new List<TileId>(o.MyHandTileIds);
            if (!closed.Remove(tile)) throw new ArgumentException("Drawn tile is missing.");
            var hand = new PlayerHand(closed, CollectOwnMelds(frame), tile);
            if (hand.IsClosed) return true;
            var context = new WinContext(tile, true, false, 1 + ModelTileMapping.RelativeSeat(o.DealerSeat, o.Seat), o.RoundWind);
            var result = YakuEvaluator.Evaluate(hand, context);
            return result.IsYakuman || result.TotalHan > 0;
        }
        private static bool[] BuildResponseMask(SeatFrame frame, EncoderStage stage, bool[]? closedKanTypes, bool[]? addedKanTypes, CancellationToken stop)
        {
            if (stage == EncoderStage.Riichi) throw new InvalidOperationException("No native riichi stage in a response window.");
            var o = frame.Observation; var events = frame.History.Events; var last = events[events.Count - 1];
            var shape = new HandAnalyzer.ModelShape(frame, stop);
            int tile = ModelTileMapping.FromTile(last.Tiles[0]);
            bool accepted = false; int kans = 0;
            foreach (var e in events)
            {
                stop.ThrowIfCancellationRequested();
                if (e.Seat == o.Seat && e.Kind == VisibleEventKind.RiichiAccepted) accepted = true;
                if (e.Kind == VisibleEventKind.OpenKan || e.Kind == VisibleEventKind.ClosedKan || e.Kind == VisibleEventKind.AddedKan) kans++;
            }
            bool chankan = last.Kind == VisibleEventKind.ChankanWindow;
            bool ron = shape.AfterCut(-1) == 0 && (shape.Waits(-1) & (1UL << tile)) != 0 && !ComputeNativeFuriten(frame, stop) && (chankan || accepted || o.RemainingWallCount == 0 || HasNativeRonYaku(frame, last.Tiles[0]));
            int[] counts = new int[34]; foreach (var t in o.MyHandTileIds) counts[ModelTileMapping.FromTile(t)]++;
            var result = new bool[46];
            bool openKan = !chankan && !accepted && o.RemainingWallCount > 0 && kans < 4 && counts[tile] == 3;
            if (stage == EncoderStage.Normal)
            {
                result[43] = ron;
                if (!chankan && !accepted && o.RemainingWallCount > 0)
                {
                    result[41] = counts[tile] >= 2; result[42] = openKan;
                    if ((last.Seat + 1) % 4 == o.Seat && tile < 27 && o.MyHandTileIds.Count > 1)
                    {
                        int rank = tile % 9;
                        for (int offset = 0; offset < 3; offset++)
                        {
                            int a = tile - offset, b = a + 1, c = a + 2;
                            if (rank - offset < 0 || rank - offset + 2 > 8) continue;
                            int x = offset == 0 ? b : a, y = offset == 2 ? b : c;
                            if (counts[x] == 0 || counts[y] == 0) continue;
                            var remaining = (int[])counts.Clone(); remaining[x]--; remaining[y]--; remaining[tile] = 0;
                            if (offset == 0 && rank < 6) remaining[tile + 3] = 0;
                            if (offset == 2 && rank > 2) remaining[tile - 3] = 0;
                            foreach (int n in remaining) if (n > 0) { result[38 + offset] = true; break; }
                        }
                    }
                }
                for (int i = 38; i <= 43; i++) result[45] |= result[i];
            }
            else if (openKan) result[tile] = true;
            if (closedKanTypes != null) Array.Clear(closedKanTypes, 0, 34);
            if (addedKanTypes != null) Array.Clear(addedKanTypes, 0, 34);
            return result;
        }
    }
}
