using System;
using System.Collections.Generic;
using System.Threading;
using Mahjong.Domain;

namespace Mahjong.Ai
{
    public sealed class EffectiveTile
    {
        internal EffectiveTile(int type, int remaining, bool redPossible)
        {
            ModelType = type;
            RemainingUpperBound = remaining;
            RedFiveRemainingUpperBound = redPossible ? 1 : 0;
        }

        public int ModelType { get; }
        /// <summary>Unseen copies, including any unseen red five. Not the actual contents of the wall.</summary>
        public int RemainingUpperBound { get; }
        public int RedFiveRemainingUpperBound { get; }
        public int NonRedRemainingUpperBound => RemainingUpperBound - RedFiveRemainingUpperBound;
    }

    public sealed class EffectiveDrawAnalysis
    {
        internal EffectiveDrawAnalysis(List<EffectiveTile> tiles, int total)
        {
            Tiles = tiles.AsReadOnly();
            TotalRemainingUpperBound = total;
        }

        public IReadOnlyList<EffectiveTile> Tiles { get; }
        public int TotalRemainingUpperBound { get; }
    }

    public sealed class DiscardAnalysis
    {
        internal DiscardAnalysis(int index, LegalActionOption action, ShantenResult shanten, EffectiveDrawAnalysis draws)
        {
            CandidateIndex = index;
            Action = action;
            Tile = action.Tile!.Value;
            Shanten = shanten;
            Draws = draws;
        }

        public int CandidateIndex { get; }
        public LegalActionOption Action { get; }
        public TileId Tile { get; }
        public bool IsRedFive => Tile.IsRedFive;
        public ShantenResult Shanten { get; }
        public EffectiveDrawAnalysis Draws { get; }
    }

    public sealed class SeatAnalysis
    {
        internal SeatAnalysis(ShantenResult shanten, EffectiveDrawAnalysis? draws, List<DiscardAnalysis> discards)
        {
            Shanten = shanten;
            Draws = draws;
            DiscardCandidates = discards.AsReadOnly();
        }

        public ShantenResult Shanten { get; }
        /// <summary>Available only for 13-tile equivalents. Otherwise inspect each discard separately.</summary>
        public EffectiveDrawAnalysis? Draws { get; }
        public IReadOnlyList<DiscardAnalysis> DiscardCandidates { get; }
    }

    public static partial class HandAnalyzer
    {
        /// <summary>
        /// Evaluate only the current viewer's candidates. A simulated discard moves to
        /// the river, so the same visible inventory applies before and after every cut.
        /// </summary>
        public static SeatAnalysis Analyze(SeatFrame frame, CancellationToken cancellationToken = default)
        {
            if (frame == null) throw new ArgumentNullException(nameof(frame));
            cancellationToken.ThrowIfCancellationRequested();
            AiObservation observation = frame.Observation;
            int melds = observation.MyMelds.Count;
            var inventory = new SeatTileCounts(frame);
            int[] counts = inventory.Closed;
            int[] fixedCounts = inventory.Fixed;
            ulong red = UnseenRedFives(frame);

            // SeatFrame already checks concealed size and fixed groups.
            var cache = new Dictionary<ulong, Distance[,]>();
            var current = Calculate(counts, melds, fixedCounts, cancellationToken, cache);
            bool thirteen = observation.MyHandTileIds.Count == 13 - melds * 3;
            var discards = new List<DiscardAnalysis>();
            if (thirteen)
                return new SeatAnalysis(current.Shanten, Effective(current.Improving, frame.VisibleCounts, red), discards);

            for (int i = 0; i < observation.LegalActions.Count; i++)
            {
                cancellationToken.ThrowIfCancellationRequested();
                LegalActionOption action = observation.LegalActions[i];
                if (action.Kind != LegalActionKind.Discard && action.Kind != LegalActionKind.Riichi) continue;
                if (!action.Tile.HasValue || !inventory.InHand(action.Tile.Value))
                    throw new ArgumentException("Discard candidate must identify a tile in hand.", nameof(frame));

                int type = ModelTileMapping.FromTile(action.Tile.Value);
                counts[type]--;
                var after = Calculate(counts, melds, fixedCounts, cancellationToken, cache);
                counts[type]++;
                var draws = Effective(after.Improving, frame.VisibleCounts, red);
                discards.Add(new DiscardAnalysis(i, action, after.Shanten, draws));
            }
            return new SeatAnalysis(current.Shanten, null, discards);
        }

        // Simulated discards stay visible even when the discarded tile was red.
        private static ulong UnseenRedFives(SeatFrame frame)
        {
            ulong unseen = (1UL << 4) | (1UL << 13) | (1UL << 22);
            void Observe(TileId tile)
            {
                if (tile.IsRedFive) unseen &= ~(1UL << ModelTileMapping.FromTile(tile));
            }

            var view = frame.Observation;
            foreach (var tile in view.MyHandTileIds) Observe(tile);
            foreach (var meld in view.VisibleMelds)
                foreach (var tile in meld.Tiles) Observe(tile);
            foreach (var tile in view.VisibleDoraIndicators) Observe(tile);
            foreach (var discard in view.VisibleDiscards) Observe(discard.Tile);
            foreach (var e in frame.History.Events)
                if (e.Kind == VisibleEventKind.Discard || e.Kind == VisibleEventKind.ChankanWindow)
                    Observe(e.Tiles[0]);
            return unseen;
        }

        private static EffectiveDrawAnalysis Effective(ulong improving, IReadOnlyList<int> visible, ulong red)
        {
            var tiles = new List<EffectiveTile>();
            int total = 0;
            for (int i = 0; i < 34; i++)
            {
                if ((improving & (1UL << i)) == 0) continue;
                int remaining = 4 - visible[i];
                if (remaining <= 0) continue;
                tiles.Add(new EffectiveTile(i, remaining, (red & (1UL << i)) != 0));
                total += remaining;
            }
            return new EffectiveDrawAnalysis(tiles, total);
        }
    }

    /// <summary>Working copies for one calculation. Never stored across observations.</summary>
    internal sealed class SeatTileCounts
    {
        private readonly bool[] _inHand = new bool[TileId.Count];
        internal int[] Closed { get; } = new int[TileId.TypeCount];
        internal int[] Fixed { get; } = new int[TileId.TypeCount];
        internal bool InHand(TileId tile) => _inHand[tile.Value];

        internal SeatTileCounts(SeatFrame frame)
        {
            foreach (TileId tile in frame.Observation.MyHandTileIds)
            {
                _inHand[tile.Value] = true;
                Closed[ModelTileMapping.FromTile(tile)]++;
            }

            var fixedIds = new HashSet<TileId>();
            foreach (var meld in frame.Observation.MyMelds)
            {
                foreach (TileId tile in meld.Tiles)
                {
                    if (InHand(tile) || !fixedIds.Add(tile))
                        throw new ArgumentException("Repeated held tile.", nameof(frame));
                    Fixed[ModelTileMapping.FromTile(tile)]++;
                }
            }
            for (int i = 0; i < TileId.TypeCount; i++)
            {
                if (frame.VisibleCounts[i] < Closed[i] + Fixed[i])
                    throw new ArgumentException("Inconsistent hand, melds or visibility.", nameof(frame));
            }
        }
    }
}
