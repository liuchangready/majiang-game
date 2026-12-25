using System;
using System.Threading;
using System.Collections.Generic;
using Mahjong.Domain;

namespace Mahjong.Ai
{
    public sealed class GoalDistance
    {
        internal GoalDistance(int gap, bool feasible)
        {
            Gap = gap;
            IsFeasible = feasible;
        }

        public int Gap { get; }
        /// <summary>Passes visible structural checks. Does not guarantee a path to winning.</summary>
        public bool IsFeasible { get; }
    }

    public sealed class GoalAnalysis
    {
        internal GoalAnalysis(GoalDistance man, GoalDistance pin, GoalDistance sou, GoalDistance dragons, GoalDistance winds, GoalDistance orphans)
        {
            ManFlush = man;
            PinFlush = pin;
            SouFlush = sou;
            BigThreeDragons = dragons;
            BigFourWinds = winds;
            ThirteenOrphans = orphans;
        }

        public GoalDistance ManFlush { get; }
        public GoalDistance PinFlush { get; }
        public GoalDistance SouFlush { get; }
        public GoalDistance BigThreeDragons { get; }
        public GoalDistance BigFourWinds { get; }
        public GoalDistance ThirteenOrphans { get; }
    }

    public static class GoalAnalyzer
    {
        private static readonly int[] OrphanTypes = { 0, 8, 9, 17, 18, 26, 27, 28, 29, 30, 31, 32, 33 };
        public static GoalAnalysis Analyze(SeatFrame frame, CancellationToken cancellationToken = default)
        {
            return AnalyzeCore(frame, null, cancellationToken);
        }

        public static GoalAnalysis AnalyzeDiscard(SeatFrame frame, int candidateIndex, CancellationToken cancellationToken = default)
        {
            if (frame == null) throw new ArgumentNullException(nameof(frame));
            if (candidateIndex < 0 || candidateIndex >= frame.Observation.LegalActions.Count) throw new ArgumentOutOfRangeException(nameof(candidateIndex));
            LegalActionOption action = frame.Observation.LegalActions[candidateIndex];
            if ((action.Kind != LegalActionKind.Discard && action.Kind != LegalActionKind.Riichi) || !action.Tile.HasValue)
                throw new ArgumentException("Not a discard candidate.", nameof(candidateIndex));
            if (frame.Observation.MyHandTileIds.Count != 14 - frame.Observation.MyMelds.Count * 3)
                throw new ArgumentException("Expected a 14-tile-equivalent hand.", nameof(frame));
            return AnalyzeCore(frame, action.Tile.Value, cancellationToken);
        }

        private static GoalAnalysis AnalyzeCore(SeatFrame frame, TileId? discarded, CancellationToken cancellationToken)
        {
            if (frame == null) throw new ArgumentNullException(nameof(frame));
            cancellationToken.ThrowIfCancellationRequested();
            var inventory = new SeatTileCounts(frame);
            var hand = inventory.Closed;
            if (discarded.HasValue)
            {
                if (!inventory.InHand(discarded.Value))
                    throw new ArgumentException("Candidate tile is not in hand.", nameof(discarded));
                hand[ModelTileMapping.FromTile(discarded.Value)]--;
            }

            return AnalyzeShape(frame.VisibleCounts, hand, inventory.Fixed, frame.Observation.MyMelds);
        }

        // Calling a public discard and cutting a tile move existing visible
        // copies. The upper bound of unseen copies stays fixed throughout.
        internal static GoalAnalysis AnalyzeShape(IReadOnlyList<int> visible, int[] hand,
            int[] fixedCounts, IReadOnlyList<AiVisibleMeld> melds)
        {
            GoalDistance Flush(int suit)
            {
                int gap = 0;
                bool feasible = true;
                for (int i = 0; i < 34; i++)
                    if (i / 9 != suit) gap += hand[i];
                foreach (AiVisibleMeld meld in melds)
                    foreach (TileId tile in meld.Tiles)
                    {
                        int t = ModelTileMapping.FromTile(tile);
                        if (t / 9 != suit) feasible = false;
                    }
                return new GoalDistance(gap, feasible);
            }
            GoalDistance Triplets(int start, int length)
            {
                int gap = 0;
                bool feasible = true;
                int otherMelds = 0;
                for (int i = start; i < start + length; i++)
                {
                    int have = Math.Min(3, hand[i] + fixedCounts[i]);
                    int missing = 3 - have;
                    gap += missing;
                    if (4 - visible[i] < missing) feasible = false;
                }
                foreach (AiVisibleMeld meld in melds)
                {
                    int t = ModelTileMapping.FromTile(meld.Tiles[0]);
                    if (t < start || t >= start + length) otherMelds++;
                }
                if (otherMelds > 4 - length) feasible = false;
                return new GoalDistance(gap, feasible);
            }
            int orphanGap = 0;
            bool pair = false;
            bool pairPossible = false;
            bool orphanFeasible = melds.Count == 0;
            foreach (int t in OrphanTypes)
            {
                if (hand[t] == 0)
                {
                    orphanGap++;
                    if (visible[t] == 4) orphanFeasible = false;
                }
                if (hand[t] >= 2) pair = true;
                if (hand[t] + (4 - visible[t]) >= 2) pairPossible = true;
            }
            if (!pair) orphanGap++;
            if (!pairPossible) orphanFeasible = false;
            return new GoalAnalysis(Flush(0), Flush(1), Flush(2), Triplets(31, 3), Triplets(27, 4), new GoalDistance(orphanGap, orphanFeasible));
        }
    }
}
