using System;
using System.Collections.Generic;
using System.Linq;
using Mahjong.Domain;

namespace Mahjong.Ai.Tests
{
    // A synthetic observer at seat 0. Hidden draws never receive physical IDs.
    // Every new visible tile is taken from the same 136-tile inventory.
    internal sealed class P34CoverageRound
    {
        private readonly HashSet<TileId> used = new HashSet<TileId>();
        private readonly List<TileId> hand = new List<TileId>();
        private readonly List<TileId> indicators = new List<TileId>();
        private readonly List<VisibleEvent> events = new List<VisibleEvent>();
        private readonly List<AiVisibleDiscard> river = new List<AiVisibleDiscard>();
        private readonly List<AiVisibleMeld> melds = new List<AiVisibleMeld>();
        private static readonly int[] Sparse = { 1,4,7,10,13,16,19,22,25,27,28,29,31 };
        private static readonly long[] StartScores = { 25000,25000,25000,25000 };
        private readonly long[] scores = (long[])StartScores.Clone();
        private int draws, sticks, cursor;
        private TileId? drawn;

        internal static SeatFrame LastDiscard()
        {
            var r = new P34CoverageRound();
            r.Start(Sparse);
            for (int i = 0; i < 70; i++)
            {
                r.Draw(i % 4);
                r.Cut(i % 4);
            }
            return r.Frame();
        }

        internal static SeatFrame Make(int id)
        {
            if (id >= 95000 && id < 95048) return ChangedRound(id);
            var r = new P34CoverageRound();
            if (id >= 200 && id < 430) r.Position(id - 200);
            else if (id >= 430 && id < 450) r.Melds(id - 430);
            else if (id >= 450 && id <= 462) r.Edge(id - 450);
            else throw new ArgumentOutOfRangeException(nameof(id));
            return r.Frame();
        }

        // Start from a separately generated target window. Insert one or two
        // private exchanges using spare physical IDs outside its visible trace.
        private static SeatFrame ChangedRound(int id)
        {
            var target = P3SyntheticRound.Create(id);
            var h = target.History;
            var history = h.Events.ToList();
            var used = new HashSet<TileId>(history.SelectMany(e => e.Tiles));
            var spare = new Queue<TileId>(Enumerable.Range(0, 136).Select(i => new TileId(i))
                .Where(t => !used.Contains(t)));
            void ReplaceOrigin(int index, int position, int after)
            {
                var origin = history[index];
                var tiles = origin.Tiles.ToArray();
                var intended = tiles[position];
                var previous = spare.Dequeue();
                tiles[position] = previous;
                history[index] = new VisibleEvent(origin.Kind, origin.Seat, tiles);
                history.Insert(after + 1, new VisibleEvent(VisibleEventKind.PrivateHandDelta,
                    origin.Seat, new[] { previous, intended }));
            }
            if (id % 3 != 0) ReplaceOrigin(0, id % 13, 1);
            if (id % 3 != 1) ReplaceOrigin(history.Count - 1, 0, history.Count - 1);
            var changed = new VisibleHistory(h.SessionId, h.DecisionKey, h.ControlEpoch,
                h.StateVersion, h.DeadlineMillis, h.Phase, h.StartingScores, h.StartingRiichiSticks, history);
            return new SeatFrame(target.Observation, changed);
        }

        private TileId Pick(int slot)
        {
            if (slot < 0)
            {
                // Leave the scripted tiles in reserve for calls and indicators.
                for (int i = 0; i < 136; i++)
                {
                    int k = cursor++ * 53 % 136;
                    if (k / 4 is 2 or 6 or 8 or 15 or 17 or 21 or 22 or 30) continue;
                    var candidate = ModelTileMapping.ToTile(k / 4, k % 4);
                    if (used.Add(candidate)) return candidate;
                }
            }
            else
            {
                int type = slot < 34 ? slot : (slot - 34) * 9 + 4;
                for (int i = 0; i < 4; i++)
                {
                    var tile = ModelTileMapping.ToTile(type, i);
                    if (ModelTileMapping.DiscardSlot(tile) == slot && used.Add(tile)) return tile;
                }
            }
            throw new InvalidOperationException("No physical copy for slot " + slot);
        }

        private void Start(IEnumerable<int> types, int marker = 21)
        {
            hand.AddRange(types.Select(Pick));
            events.Add(new VisibleEvent(VisibleEventKind.Start, 0, hand));
            Dora(marker);
        }

        private void Dora(int slot)
        {
            indicators.Add(Pick(slot));
            events.Add(new VisibleEvent(VisibleEventKind.DoraRevealed, -1, new[] { indicators.Last() }));
        }

        private void Draw(int seat, int slot = -1, bool rinshan = false)
        {
            var kind = rinshan ? VisibleEventKind.RinshanDraw : draws == 0 ? VisibleEventKind.DealerDraw : VisibleEventKind.Draw;
            if (++draws > 70) throw new InvalidOperationException("No draw remaining.");
            if (seat == 0)
            {
                drawn = Pick(slot);
                hand.Add(drawn.Value);
            }
            events.Add(new VisibleEvent(kind, seat, seat == 0 ? new[] { drawn!.Value } : Array.Empty<TileId>()));
        }

        private void Cut(int seat, int slot = -1, bool fromHand = false)
        {
            var tile = seat == 0 ? drawn!.Value : Pick(slot);
            if (seat == 0) { hand.Remove(tile); drawn = null; }
            river.Add(new AiVisibleDiscard(seat, tile));
            events.Add(new VisibleEvent(VisibleEventKind.Discard, seat, new[] { tile }, tsumogiri: !fromHand));
        }

        private void Call(int actor, int type, bool kan = false)
        {
            var source = river.Last();
            river.RemoveAt(river.Count - 1);
            var group = new List<TileId> { source.Tile };
            for (int i = 0; i < (kan ? 3 : 2); i++)
            {
                if (actor == 0)
                {
                    var t = hand.First(t => ModelTileMapping.FromTile(t) == type);
                    hand.Remove(t);
                    group.Add(t);
                }
                else group.Add(Pick(i == 2 && type < 27 && type % 9 == 4 ? 34 + type / 9 : type));
            }
            melds.Add(new AiVisibleMeld(actor, group));
            events.Add(new VisibleEvent(kan ? VisibleEventKind.OpenKan : VisibleEventKind.Pon, actor, group, source.Seat));
        }

        private void Ankan(int actor, int type)
        {
            TileId[] group = actor == 0 ? hand.Where(t => ModelTileMapping.FromTile(t) == type).ToArray()
                : Enumerable.Range(0,4).Select(_ => Pick(type)).ToArray();
            if (actor == 0) { foreach (var t in group) hand.Remove(t); drawn = null; }
            melds.Add(new AiVisibleMeld(actor, group));
            events.Add(new VisibleEvent(VisibleEventKind.ClosedKan, actor, group));
        }

        // First six forward positions and eighteen reverse positions. A late
        // pon skips seats without spending a wall draw, even at the last index.
        private void Position(int id)
        {
            int group = id / 23, offset = id % 23;
            int actor = group == 0 ? 0 : 1 + (group - 1) % 3;
            bool kan = group == 0 || group is >= 4 and <= 6;
            bool pon = group is >= 1 and <= 3;
            int anchor = Math.Max(0, offset - 17);
            int end = offset < 18 ? offset : anchor;
            Start(actor == 0 ? Sparse.Take(10).Concat(new[] {8,8,8}) : Sparse);
            for (int cycle = 0; cycle <= end; cycle++)
            {
                bool skip = end == 17 && cycle is 1 or 2;
                int last = cycle == end ? Math.Max(1, actor) : 3;
                for (int seat = 0; seat <= last; seat++)
                {
                    bool target = cycle == anchor && seat == actor;
                    int tile = target ? 36 : pon && cycle == anchor && seat == actor - 1 ? 2
                        : skip && seat == 0 ? (cycle == 1 ? 6 : 15) : -1;
                    if (skip && seat == 1) continue;
                    if (skip && seat == 2) Call(2, cycle == 1 ? 6 : 15);
                    else if (target && pon) Call(actor, 2);
                    else Draw(seat, target && actor == 0 ? 8 : tile);
                    if (target && kan)
                    {
                        Ankan(actor, actor == 0 ? 8 : 17);
                        Dora(30);
                        Draw(actor, tile, true);
                    }
                    if (target && !kan && !pon)
                        events.Add(new VisibleEvent(VisibleEventKind.RiichiDeclared, actor, Array.Empty<TileId>()));
                    Cut(seat, tile, seat != 0 && (target || (skip && seat == 2)));
                    if (target && !kan && !pon && cycle < end)
                    {
                        events.Add(new VisibleEvent(VisibleEventKind.RiichiAccepted, actor, Array.Empty<TileId>()));
                        scores[actor] -= 1000;
                        sticks++;
                    }
                }
            }
        }

        private void Melds(int id)
        {
            int actor = id / 4;
            if (actor == 4)
            {
                Start(Sparse);
                for (int n = 0; n < 4; n++)
                    for (int seat = 0; seat < 4; seat++)
                    {
                        int slot = seat == id % 4 ? 30 : -1;
                        Draw(seat, slot);
                        Cut(seat, slot);
                    }
                return;
            }
            // Four open kans by a single player. Rotate the red-containing set
            // through every group. Each quad contributes all four physical IDs.
            int[] types = { 0,9,18,4 };
            (types[3], types[id % 4]) = (types[id % 4], types[3]);
            var held = new List<int>();
            foreach (int type in types) held.AddRange(new[] {type,type,type == 4 ? 34 : type});
            held.Add(31);
            Start(actor == 0 ? held : new List<int> { 1,5,8,10,13,16,19,22,25,27,28,29,31 });
            int current = 0;
            for (int i = 0; i < types.Length; i++)
            {
                while (current != (actor + 3) % 4)
                {
                    int filler = current switch { 0 => 2, 1 => 6, 2 => 17, _ => 30 };
                    Draw(current, filler);
                    Cut(current, filler);
                    current = (current + 1) % 4;
                }
                Draw(current, types[i]);
                Cut(current, types[i]);
                Call(actor, types[i], true);
                Draw(actor, 15, true);
                Cut(actor, 15);
                Dora(i == 3 ? 36 : 21);
                current = (actor + 1) % 4;
            }
            Draw(current, 32);
            if (current != 0) Cut(current, 32);
        }

        private void Edge(int id)
        {
            if (id is 11 or 12)
            {
                Start(new[] { 0,0,0,3,4,5,15,16,17,21,21,27,27 });
                Draw(0, 33);
                Cut(0);
                for (int s = 1; s < 4; s++) { Draw(s); Cut(s, 27 + s); }
                Draw(0, 32);
                Swap(hand[4], id == 11 ? 34 : 8);
                return;
            }
            if (id == 10)
            {
                // Five pairs and six distinct types. Every unseen tile makes
                // progress, so the first-hit distribution has no later tail.
                Start(new[] { 0,0,0,0,12,12,13,13,23,23,28,28,33 });
                Draw(0, 31);
                Cut(0);
                Draw(1);
                Cut(1, 30);
                return;
            }
            if (id == 0) { Start(Sparse); Draw(0, 31); return; }
            if (id == 1)
            {
                Start(Sparse.Take(12).Append(22));
                Draw(0, 0);
                Cut(0);
                Draw(1);
                Cut(1, 36);
                return;
            }

            // The first five models exercise changes at different origins.
            // The last three keep a genuine public river before/after the swap.
            Start(Sparse);
            void Swap(TileId previous, int slot)
            {
                var next = Pick(slot);
                int index = hand.IndexOf(previous);
                hand[index] = next;
                if (drawn == previous) drawn = next;
                events.Add(new VisibleEvent(VisibleEventKind.PrivateHandDelta, 0, new[] {previous, next}));
            }
            if (id == 2) Swap(hand[1], 34);
            if (id >= 8)
            {
                Draw(0, 0);
                Cut(0);
                for (int s = 1; s < 4; s++) { Draw(s); Cut(s, 8 + s); }
            }
            Draw(0, 30);
            switch (id)
            {
                case 3: case 8: Swap(drawn!.Value, 35); break;
                case 4: case 9: Swap(hand[1], 34); break;
                case 5: Swap(hand[1], 34); Swap(hand[1], 32); break;
                case 6: Swap(drawn!.Value, 35); Swap(drawn!.Value, 36); break;
                case 7: Swap(drawn!.Value, 34); Cut(0); Draw(1); Cut(1, 2); break;
            }
        }

        private SeatFrame Frame()
        {
            var key = new DecisionKey("p34", 0, "coverage");
            var phase = drawn.HasValue ? RoundPhase.Discard : RoundPhase.ResponseWindow;
            var actions = drawn.HasValue
                ? hand.Select(t => new LegalActionOption(LegalActionKind.Discard,0,t)).ToArray()
                : new[] { new LegalActionOption(LegalActionKind.Pass,0) };
            var o = new AiObservation("s", key, 0, 1, 99, phase, 0, 1, 0, 0, sticks, 70 - draws,
                hand, drawn, melds.Where(m => m.Seat == 0).ToArray(), melds, river, indicators, scores, actions);
            return new SeatFrame(o, new VisibleHistory("s", key, 0, 1, 99, phase, StartScores, 0, events));
        }
    }
}
