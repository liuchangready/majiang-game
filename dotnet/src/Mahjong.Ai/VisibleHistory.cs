using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using Mahjong.Domain;

namespace Mahjong.Ai
{
    /// <summary>Facts already projected for one seat; no authoritative state is retained.</summary>
    public enum VisibleEventKind : byte
    {
        Start, Draw, DealerDraw, RinshanDraw, Discard, Chi, Pon, OpenKan, ClosedKan, AddedKan,
        ChankanWindow, RiichiDeclared, RiichiAccepted, DoraRevealed, PrivateHandDelta
    }

    public sealed class VisibleEvent
    {
        private readonly ReadOnlyCollection<TileId> _tiles;

        public VisibleEvent(VisibleEventKind kind, int seat, IReadOnlyList<TileId> tiles,
            int? sourceSeat = null, bool? tsumogiri = null)
        {
            if (!Enum.IsDefined(typeof(VisibleEventKind), kind)) throw new ArgumentOutOfRangeException(nameof(kind));
            if (kind == VisibleEventKind.DoraRevealed)
            {
                if (seat != -1) throw new ArgumentOutOfRangeException(nameof(seat));
            }
            else AiGuard.CheckSeat(seat, nameof(seat));
            if (sourceSeat.HasValue) AiGuard.CheckSeat(sourceSeat.Value, nameof(sourceSeat));
            if (tiles == null) throw new ArgumentNullException(nameof(tiles));
            var copy = new List<TileId>(tiles.Count);
            var seen = new HashSet<TileId>();
            foreach (TileId tile in tiles)
            {
                if (!seen.Add(tile)) throw new ArgumentException("Repeated physical tile.", nameof(tiles));
                copy.Add(tile);
            }
            bool meld = kind == VisibleEventKind.Chi || kind == VisibleEventKind.Pon || kind == VisibleEventKind.OpenKan;
            if (meld != sourceSeat.HasValue || (sourceSeat.HasValue && sourceSeat.Value == seat))
                throw new ArgumentException("Only an open meld has a distinct source seat.", nameof(sourceSeat));
            if (tsumogiri.HasValue && kind != VisibleEventKind.Discard)
                throw new ArgumentException("Only discards carry a tsumogiri flag.", nameof(tsumogiri));
            int count = copy.Count;
            switch (kind)
            {
                case VisibleEventKind.Start: if (count != 13) throw new ArgumentException("Start needs 13 tiles.", nameof(tiles)); break;
                case VisibleEventKind.Draw:
                case VisibleEventKind.DealerDraw:
                case VisibleEventKind.RinshanDraw: if (count > 1) throw new ArgumentException("Draw has at most one visible tile.", nameof(tiles)); break;
                case VisibleEventKind.Discard:
                case VisibleEventKind.DoraRevealed:
                case VisibleEventKind.AddedKan:
                case VisibleEventKind.ChankanWindow: if (count != 1) throw new ArgumentException("Event needs one tile.", nameof(tiles)); break;
                case VisibleEventKind.Chi:
                case VisibleEventKind.Pon: if (count != 3) throw new ArgumentException("Meld needs three tiles.", nameof(tiles)); break;
                case VisibleEventKind.OpenKan:
                case VisibleEventKind.ClosedKan: if (count != 4) throw new ArgumentException("Kan needs four tiles.", nameof(tiles)); break;
                case VisibleEventKind.RiichiDeclared:
                case VisibleEventKind.RiichiAccepted: if (count != 0) throw new ArgumentException("Riichi marker has no tile.", nameof(tiles)); break;
                case VisibleEventKind.PrivateHandDelta: if (count != 2) throw new ArgumentException("Delta needs removed then added tile.", nameof(tiles)); break;
            }
            if (kind == VisibleEventKind.Pon || kind == VisibleEventKind.OpenKan || kind == VisibleEventKind.ClosedKan)
                for (int i = 1; i < copy.Count; i++)
                    if (!copy[i].SameType(copy[0])) throw new ArgumentException("Meld tiles must share a type.", nameof(tiles));
            if (kind == VisibleEventKind.Chi)
            {
                var ordered = new List<TileId>(copy); ordered.Sort();
                if (!ordered[0].IsNumberTile || ordered[0].Suit != ordered[1].Suit || ordered[1].Suit != ordered[2].Suit ||
                    ordered[1].Rank != ordered[0].Rank + 1 || ordered[2].Rank != ordered[1].Rank + 1)
                    throw new ArgumentException("Chi must be a consecutive sequence.", nameof(tiles));
            }
            Kind = kind; Seat = seat; SourceSeat = sourceSeat; Tsumogiri = tsumogiri;
            _tiles = copy.AsReadOnly();
        }

        public VisibleEventKind Kind { get; }
        public int Seat { get; }
        public int? SourceSeat { get; }
        public bool? Tsumogiri { get; }
        public IReadOnlyList<TileId> Tiles => _tiles;
    }

    /// <summary>Identity binds the projected history to exactly one decision window.</summary>
    public sealed class VisibleHistory
    {
        private readonly ReadOnlyCollection<VisibleEvent> _events;
        private readonly ReadOnlyCollection<long> _startingScores;
        public VisibleHistory(string sessionId, DecisionKey decisionKey, long controlEpoch,
            long stateVersion, long deadlineMillis, RoundPhase phase, IReadOnlyList<long> startingScores,
            int startingRiichiSticks, IReadOnlyList<VisibleEvent> events)
        {
            SessionId = AiGuard.RequireText(sessionId, nameof(sessionId));
            AiGuard.RequireText(decisionKey.RoundId, nameof(decisionKey));
            AiGuard.RequireText(decisionKey.DecisionId, nameof(decisionKey));
            AiGuard.CheckSeat(decisionKey.Seat, nameof(decisionKey));
            AiGuard.CheckNonNegative(controlEpoch, nameof(controlEpoch));
            AiGuard.CheckNonNegative(stateVersion, nameof(stateVersion));
            AiGuard.CheckNonNegative(deadlineMillis, nameof(deadlineMillis));
            if (phase < RoundPhase.Stacking || phase > RoundPhase.RoundEnd) throw new ArgumentOutOfRangeException(nameof(phase));
            if (startingScores == null) throw new ArgumentNullException(nameof(startingScores));
            if (startingScores.Count != 4) throw new ArgumentException("Four starting scores are required.", nameof(startingScores));
            AiGuard.CheckNonNegative(startingRiichiSticks, nameof(startingRiichiSticks));
            _startingScores = new List<long>(startingScores).AsReadOnly();
            StartingRiichiSticks = startingRiichiSticks;
            if (events == null) throw new ArgumentNullException(nameof(events));
            var copy = new List<VisibleEvent>(events.Count);
            foreach (VisibleEvent entry in events)
            {
                if (entry == null) throw new ArgumentException("Null event.", nameof(events));
                if (entry.Kind == VisibleEventKind.Start && copy.Count != 0)
                    throw new ArgumentException("Start occurs exactly once, first.", nameof(events));
                if ((entry.Kind == VisibleEventKind.Draw || entry.Kind == VisibleEventKind.DealerDraw ||
                     entry.Kind == VisibleEventKind.RinshanDraw || entry.Kind == VisibleEventKind.Start ||
                     entry.Kind == VisibleEventKind.PrivateHandDelta) && entry.Seat != decisionKey.Seat && entry.Tiles.Count != 0)
                    throw new ArgumentException("Another seat's private tiles cannot enter history.", nameof(events));
                if ((entry.Kind == VisibleEventKind.Draw || entry.Kind == VisibleEventKind.DealerDraw ||
                     entry.Kind == VisibleEventKind.RinshanDraw) && entry.Seat == decisionKey.Seat && entry.Tiles.Count != 1)
                    throw new ArgumentException("The viewer's draw needs its physical tile.", nameof(events));
                if (entry.Kind == VisibleEventKind.PrivateHandDelta && entry.Seat != decisionKey.Seat)
                    throw new ArgumentException("A private hand delta is owner-only.", nameof(events));
                copy.Add(entry);
            }
            if (copy.Count == 0 || copy[0].Kind != VisibleEventKind.Start || copy[0].Seat != decisionKey.Seat)
                throw new ArgumentException("History requires the viewer's initial thirteen tiles.", nameof(events));
            DecisionKey = decisionKey; ControlEpoch = controlEpoch; StateVersion = stateVersion;
            DeadlineMillis = deadlineMillis; Phase = phase; _events = copy.AsReadOnly();
        }
        public int Version => 1;
        public string SessionId { get; }
        public DecisionKey DecisionKey { get; }
        public long ControlEpoch { get; }
        public long StateVersion { get; }
        public long DeadlineMillis { get; }
        public RoundPhase Phase { get; }
        public IReadOnlyList<long> StartingScores => _startingScores;
        public int StartingRiichiSticks { get; }
        /// <summary>List position is the seat-visible sequence; hidden events occupy no position.</summary>
        public IReadOnlyList<VisibleEvent> Events => _events;
    }

    public sealed class SeatFrame
    {
        private readonly ReadOnlyCollection<int> _visibleCounts;
        public SeatFrame(AiObservation observation, VisibleHistory history)
        {
            Observation = observation ?? throw new ArgumentNullException(nameof(observation));
            History = history ?? throw new ArgumentNullException(nameof(history));
            if (observation.SessionId != history.SessionId || observation.DecisionKey != history.DecisionKey ||
                observation.ControlEpoch != history.ControlEpoch || observation.StateVersion != history.StateVersion ||
                observation.DecisionDeadlineMillis != history.DeadlineMillis || observation.Phase != history.Phase)
                throw new ArgumentException("History and observation belong to different decision windows.", nameof(history));
            var hand = new HashSet<TileId>();
            TileId? drawn = null;
            foreach (VisibleEvent entry in history.Events)
            {
                if (entry.Seat != observation.Seat) continue;
                switch (entry.Kind)
                {
                    case VisibleEventKind.Start:
                        if (hand.Count != 0) throw new ArgumentException("Repeated start.", nameof(history));
                        foreach (TileId tile in entry.Tiles) Add(hand, tile);
                        break;
                    case VisibleEventKind.Draw:
                    case VisibleEventKind.DealerDraw:
                    case VisibleEventKind.RinshanDraw:
                        if (drawn.HasValue) throw new ArgumentException("HandMismatch: previous draw not consumed.", nameof(history));
                        Add(hand, entry.Tiles[0]); drawn = entry.Tiles[0]; break;
                    case VisibleEventKind.Discard:
                    case VisibleEventKind.AddedKan:
                        Remove(hand, entry.Tiles[0]); drawn = null; break;
                    case VisibleEventKind.Chi:
                    case VisibleEventKind.Pon:
                    case VisibleEventKind.OpenKan:
                        // The first tile is the public called tile, not a hand tile.
                        for (int i = 1; i < entry.Tiles.Count; i++) Remove(hand, entry.Tiles[i]);
                        drawn = null;
                        break;
                    case VisibleEventKind.ClosedKan:
                        foreach (TileId tile in entry.Tiles) Remove(hand, tile);
                        drawn = null;
                        break;
                    case VisibleEventKind.PrivateHandDelta:
                        Remove(hand, entry.Tiles[0]); Add(hand, entry.Tiles[1]);
                        if (drawn == entry.Tiles[0]) drawn = entry.Tiles[1];
                        break;
                }
            }
            if (!hand.SetEquals(observation.MyHandTileIds))
                throw new ArgumentException("HandMismatch: history does not reconstruct the current hand.", nameof(history));
            if (observation.MyDrawnTileId != drawn)
                throw new ArgumentException("HandMismatch: drawn-tile evidence differs from history.", nameof(observation));
            int baseSize = 13 - observation.MyMelds.Count * 3;
            if (baseSize < 1 || (hand.Count != baseSize && hand.Count != baseSize + 1) ||
                (drawn.HasValue && hand.Count != baseSize + 1))
                throw new ArgumentException("HandMismatch: hand size is inconsistent with melds.", nameof(observation));
            var visible = new HashSet<TileId>(hand);
            foreach (AiVisibleDiscard discard in observation.VisibleDiscards) visible.Add(discard.Tile);
            foreach (AiVisibleMeld meld in observation.VisibleMelds)
                foreach (TileId tile in meld.Tiles) visible.Add(tile);
            foreach (TileId tile in observation.VisibleDoraIndicators) visible.Add(tile);
            foreach (VisibleEvent entry in history.Events)
                if (entry.Kind == VisibleEventKind.Discard || entry.Kind == VisibleEventKind.ChankanWindow)
                    foreach (TileId tile in entry.Tiles) visible.Add(tile);
            var counts = new int[TileId.TypeCount];
            foreach (TileId tile in visible) counts[ModelTileMapping.FromTile(tile)]++;
            _visibleCounts = Array.AsReadOnly(counts);
        }
        private static void Add(HashSet<TileId> hand, TileId tile)
        {
            if (!hand.Add(tile)) throw new ArgumentException("HandMismatch: tile already in hand.");
        }
        private static void Remove(HashSet<TileId> hand, TileId tile)
        {
            if (!hand.Remove(tile)) throw new ArgumentException("HandMismatch: tile missing from hand.");
        }
        public int Version => 1;
        public AiObservation Observation { get; }
        public VisibleHistory History { get; }
        /// <summary>Current known physical tiles deduplicated across claimed rivers and melds, in model order.</summary>
        public IReadOnlyList<int> VisibleCounts => _visibleCounts;
    }
}
