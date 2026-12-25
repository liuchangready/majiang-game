using System;
using System.Collections.Generic;
using Mahjong.Domain;

namespace Mahjong.Ai
{
    public sealed class EncoderActionMap
    {
        private readonly int[] slots;
        private readonly AiObservation observation;
        private readonly EncoderStage stage;
        internal EncoderActionMap(int[] slots, AiObservation observation, EncoderStage stage) { this.slots = slots; this.observation = observation; this.stage = stage; }
        internal bool BelongsTo(AiObservation value) => ReferenceEquals(observation, value);
        public int CandidateCount => slots.Length;
        public int SlotForCandidate(int index) => slots[index];
        public bool[] Intersect(IReadOnlyList<bool> nativeMask)
        {
            if (nativeMask == null || nativeMask.Count != 46) throw new ArgumentException("Native mask must have 46 elements.", nameof(nativeMask));
            var result = new bool[46];
            foreach (int slot in slots) if (slot >= 0 && slot != 44 && nativeMask[slot]) result[slot] = true;
            bool any = false; foreach (bool enabled in result) any |= enabled;
            if (!any) throw new InvalidOperationException("Empty candidate and encoder mask intersection.");
            return result;
        }
        public int PreferredCandidate(int slot)
        {
            if (slot < 0 || slot >= 46 || slot == 44) throw new ArgumentOutOfRangeException(nameof(slot));
            if (stage == EncoderStage.Normal && slot == 37) throw new InvalidOperationException("Riichi requires a secondary phase.");
            if (stage == EncoderStage.Normal && slot == 42)
            {
                int type = -1;
                for (int i = 0; i < slots.Length; i++) if (slots[i] == 42)
                {
                    int current = ModelTileMapping.FromTile(observation.LegalActions[i].Tile!.Value);
                    if (type >= 0 && current != type) throw new InvalidOperationException("Multiple kan types require a secondary phase.");
                    type = current;
                }
            }
            int best = -1, priority = -1;
            for (int i = 0; i < slots.Length; i++) if (slots[i] == slot)
            {
                var action = observation.LegalActions[i]; int p = 0;
                if ((action.Kind == LegalActionKind.Discard || action.Kind == LegalActionKind.Riichi) && action.Tile.HasValue && action.Tile == observation.MyDrawnTileId) p = 1;
                if (action.Kind == LegalActionKind.Chi || action.Kind == LegalActionKind.Pon) for (int j = 1; j < action.Tiles.Count; j++) if (action.Tiles[j].IsRedFive) p = 1;
                if (p > priority) { best = i; priority = p; }
            }
            if (best < 0) throw new InvalidOperationException("Slot has no candidate.");
            return best;
        }
    }

    public static partial class Local1300V4Encoder
    {
        /// <summary>Maps original candidate indices; -1 marks a candidate outside the selected secondary phase.</summary>
        public static EncoderActionMap MapCandidates(AiObservation observation, EncoderStage stage)
        {
            if (observation == null) throw new ArgumentNullException(nameof(observation));
            if (!Enum.IsDefined(typeof(EncoderStage), stage)) throw new ArgumentOutOfRangeException(nameof(stage));
            var slots = new int[observation.LegalActions.Count];
            bool any = false;
            for (int i = 0; i < slots.Length; i++)
            {
                LegalActionOption action = observation.LegalActions[i];
                // Validate the entire window even when only one kind participates in a second phase.
                int normal = NormalSlot(observation, action);
                if (stage == EncoderStage.Riichi) slots[i] = action.Kind == LegalActionKind.Riichi ? ModelTileMapping.DiscardSlot(action.Tile!.Value) : -1;
                else if (stage == EncoderStage.Kan) slots[i] = action.Kind == LegalActionKind.Kan ? ModelTileMapping.FromTile(action.Tile!.Value) : -1;
                else slots[i] = normal;
                any |= slots[i] >= 0;
            }
            if (!any) throw new InvalidOperationException("No candidates for encoder stage.");
            return new EncoderActionMap(slots, observation, stage);
        }
        private static int NormalSlot(AiObservation observation, LegalActionOption a)
        {
            switch (a.Kind)
            {
                case LegalActionKind.Discard:
                case LegalActionKind.Riichi:
                    if (!a.Tile.HasValue || !Contains(observation.MyHandTileIds, a.Tile.Value)) throw new InvalidOperationException("Candidate hand tile unavailable.");
                    return a.Kind == LegalActionKind.Discard ? ModelTileMapping.DiscardSlot(a.Tile.Value) : 37;
                case LegalActionKind.Chi:
                    if (!a.Tile.HasValue || a.Tiles.Count != 3 || a.Tiles[0] != a.Tile.Value || !Contains(observation.MyHandTileIds, a.Tiles[1]) || !Contains(observation.MyHandTileIds, a.Tiles[2])) throw new InvalidOperationException("Incomplete chi candidate.");
                    TileId called = a.Tile.Value; TileId x = a.Tiles[1]; TileId y = a.Tiles[2];
                    if (called == x || called == y || !called.IsNumberTile || called.Suit != x.Suit || called.Suit != y.Suit || x == y) throw new InvalidOperationException("Invalid chi candidate.");
                    if (!IsLastDiscard(observation, called) || !FromPreviousSeat(observation, called)) throw new InvalidOperationException("Chi does not target the last public discard.");
                    int min = Math.Min(called.Rank, Math.Min(x.Rank, y.Rank)); int max = Math.Max(called.Rank, Math.Max(x.Rank, y.Rank));
                    if (max - min != 2 || called.Rank == x.Rank || called.Rank == y.Rank || x.Rank == y.Rank) throw new InvalidOperationException("Invalid chi sequence.");
                    return 38 + called.Rank - min;
                case LegalActionKind.Pon:
                    if (!a.Tile.HasValue || a.Tiles.Count != 3 || a.Tiles[0] != a.Tile.Value || !Contains(observation.MyHandTileIds, a.Tiles[1]) || !Contains(observation.MyHandTileIds, a.Tiles[2]) || a.Tiles[1] == a.Tiles[2] || !a.Tile.Value.SameType(a.Tiles[1]) || !a.Tile.Value.SameType(a.Tiles[2])) throw new InvalidOperationException("Incomplete pon candidate.");
                    if (!IsLastDiscard(observation, a.Tile.Value)) throw new InvalidOperationException("Pon does not target the last public discard.");
                    return 41;
                case LegalActionKind.Kan:
                    if (!ValidKan(observation, a)) throw new InvalidOperationException("Incomplete kan candidate.");
                    return 42;
                case LegalActionKind.Tsumo:
                case LegalActionKind.Ron: return 43;
                case LegalActionKind.Pass: return 45;
                default: throw new InvalidOperationException("Unmappable candidate: " + a.Kind);
            }
        }
        public static bool TryLastTurnPass(SeatFrame frame, EncoderActionMap map, IReadOnlyList<bool> nativeMask, out int candidateIndex)
        {
            if (frame == null || map == null) throw new ArgumentNullException(frame == null ? nameof(frame) : nameof(map));
            if (!map.BelongsTo(frame.Observation)) throw new ArgumentException("Map is bound to another observation.", nameof(map));
            if (nativeMask == null || nativeMask.Count != 46) throw new ArgumentException("Native mask must have 46 elements.", nameof(nativeMask));
            candidateIndex = -1;
            foreach (bool bit in nativeMask) if (bit) return false;
            var events = DeferPendingIndicators(frame).History.Events;
            if (events[events.Count - 1].Kind != VisibleEventKind.Discard) return false;
            int draws = 0;
            foreach (VisibleEvent e in events) if (e.Kind == VisibleEventKind.Draw || e.Kind == VisibleEventKind.DealerDraw || e.Kind == VisibleEventKind.RinshanDraw) draws++;
            if (draws != 70) return false;
            for (int i = 0; i < map.CandidateCount; i++)
            {
                int slot = map.SlotForCandidate(i);
                if (slot == 45) { if (candidateIndex >= 0) { candidateIndex = -1; return false; } candidateIndex = i; }
                else if (slot < 38 || slot > 42) { candidateIndex = -1; return false; }
            }
            return candidateIndex >= 0;
        }
        private static bool ValidKan(AiObservation o, LegalActionOption a)
        {
            if (!a.Tile.HasValue || a.Tiles.Count != 4 || a.Tiles[0] != a.Tile.Value) return false;
            var seen = new HashSet<TileId>(); int own = 0;
            foreach (TileId tile in a.Tiles) { if (!tile.SameType(a.Tile.Value) || !seen.Add(tile)) return false; if (Contains(o.MyHandTileIds, tile)) own++; }
            if (own == 4) return true;
            if (own == 3 && IsLastDiscard(o, a.Tile.Value) && !Contains(o.MyHandTileIds, a.Tile.Value)) return true;
            if (own == 1 && Contains(o.MyHandTileIds, a.Tile.Value))
            {
                foreach (AiVisibleMeld meld in o.MyMelds)
                {
                    if (meld.Tiles.Count != 3) continue;
                    bool matches = true; foreach (TileId tile in meld.Tiles) if (!seen.Contains(tile)) matches = false;
                    if (matches) return true;
                }
            }
            return false;
        }
        private static bool FromPreviousSeat(AiObservation o, TileId tile)
        {
            foreach (var d in o.VisibleDiscards)
                if (d.Tile == tile) return (d.Seat + 1) % 4 == o.Seat;
            return false;
        }
        private static bool IsLastDiscard(AiObservation o, TileId tile)
        {
            // TableActor groups the river projection by seat, not by public event order.
            if (o.BasicContext?.LastDiscard != tile || Contains(o.MyHandTileIds, tile)) return false;
            foreach (var discard in o.VisibleDiscards)
                if (discard.Tile == tile) return !discard.IsClaimed && discard.Seat != o.Seat;
            return false;
        }
        private static bool Contains(IReadOnlyList<TileId> tiles, TileId value)
        { foreach (TileId tile in tiles) if (tile == value) return true; return false; }
    }
}
