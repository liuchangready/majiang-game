using System;
using System.Collections.Generic;
using System.Threading;
using Mahjong.Domain;

namespace Mahjong.Ai
{
    public static partial class Local1300V4Encoder
    {
        /// <summary>
        /// Reconstructs the declaration-time vectors retained in rows 875 and 876.
        /// Masks use model tile order. False means the event stream does not establish
        /// a declaration directly following an unmodified own draw.
        /// </summary>
        public static bool TryReconstructRiichiDiscardRows(SeatFrame frame, out ulong keep, out ulong improve,
            CancellationToken cancellationToken = default)
        {
            if (frame == null) throw new ArgumentNullException(nameof(frame));
            keep = improve = 0;
            var hand = new HashSet<TileId>();
            int melds = 0;
            TileId? drawn = null;
            bool validDraw = false;
            foreach (var e in frame.History.Events)
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (e.Seat != frame.Observation.Seat) continue;
                switch (e.Kind)
                {
                    case VisibleEventKind.Start:
                        foreach (var tile in e.Tiles) hand.Add(tile);
                        break;
                    case VisibleEventKind.Draw:
                    case VisibleEventKind.DealerDraw:
                    case VisibleEventKind.RinshanDraw:
                        hand.Add(e.Tiles[0]); drawn = e.Tiles[0]; validDraw = true;
                        break;
                    case VisibleEventKind.PrivateHandDelta:
                        hand.Remove(e.Tiles[0]); hand.Add(e.Tiles[1]); validDraw = false;
                        break;
                    case VisibleEventKind.Discard:
                    case VisibleEventKind.AddedKan:
                        hand.Remove(e.Tiles[0]); validDraw = false; drawn = null;
                        break;
                    case VisibleEventKind.Chi:
                    case VisibleEventKind.Pon:
                    case VisibleEventKind.OpenKan:
                        for (int i = 1; i < e.Tiles.Count; i++) hand.Remove(e.Tiles[i]);
                        melds++; validDraw = false; drawn = null;
                        break;
                    case VisibleEventKind.ClosedKan:
                        foreach (var tile in e.Tiles) hand.Remove(tile);
                        melds++; validDraw = false; drawn = null;
                        break;
                    case VisibleEventKind.RiichiDeclared:
                        if (!validDraw || !drawn.HasValue || hand.Count != 14 - 3 * melds) return false;
                        var counts = new int[34];
                        foreach (var tile in hand) counts[ModelTileMapping.FromTile(tile)]++;
                        int drawType = ModelTileMapping.FromTile(drawn.Value);
                        counts[drawType]--;
                        int before = ModelDistance(counts, melds, cancellationToken);
                        counts[drawType]++;
                        for (int t = 0; t < 34; t++)
                        {
                            if (counts[t] == 0) continue;
                            counts[t]--;
                            int after = ModelDistance(counts, melds, cancellationToken);
                            counts[t]++;
                            if (after == before) keep |= 1UL << t;
                            if (after < before) improve |= 1UL << t;
                        }
                        return true;
                }
            }
            return false;
        }

        private static int ModelDistance(int[] counts, int melds, CancellationToken stop)
        {
            var value = HandAnalyzer.CalculateShanten(counts, melds, stop);
            return Math.Min(value.Standard, Math.Min(value.DistinctSevenPairs ?? 99, value.ThirteenOrphans ?? 99));
        }
    }
}
