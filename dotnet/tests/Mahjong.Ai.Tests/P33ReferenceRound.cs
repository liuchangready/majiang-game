using System;
using System.Collections.Generic;
using System.Linq;
using Mahjong.Domain;

namespace Mahjong.Ai.Tests
{
    // Independent model-space descriptions. Only public events and the observer's
    // own draws are present. Responses intentionally expose just Pass to the host.
    internal static class P33ReferenceRound
    {
        internal static (SeatFrame Frame, EncoderStage Stage) Make(int id)
        {
            if (id < 100 || id > 125) throw new ArgumentOutOfRangeException(nameof(id));
            var stage = id == 101 ? EncoderStage.Riichi : id == 107 ? EncoderStage.Kan : EncoderStage.Normal;
            var used = new bool[136];
            TileId Pick(int type)
            {
                bool red = type >= 34;
                if (red) type = (type - 34) * 9 + 4;
                for (int c = 0; c < 4; c++)
                {
                    var tile = ModelTileMapping.ToTile(type, c);
                    if (tile.IsRedFive != red || used[tile.Value]) continue;
                    used[tile.Value] = true;
                    return tile;
                }
                throw new InvalidOperationException("Fixture exhausted a tile.");
            }
            int dealer = id is 108 or 109 or 110 or 122 or 123 or 125 ? 3 : 0;
            int[] initial = id switch
            {
                121 => new[] { 0,0,0,1,2,12,13,14,24,25,26,27,27 },
                116 or 117 => new[] { 0,1,2,3,34,5,15,16,17,21,22,27,27 },
                106 or 107 => new[] { 0,0,0,0,9,9,9,9,11,12,13,27,27 },
                124 => new[] { 0,0,0,0,10,11,12,18,19,20,21,22,27 },
                125 => new[] { 27,27,18,19,20,12,13,14,21,22,28,28,33 },
                108 or 122 or 123 => new[] { 2,3,4,4,5,6,9,10,11,18,19,20,31 },
                109 => new[] { 0,0,0,3,34,5,15,16,17,21,21,27,27 },
                110 => new[] { 0,1,2,8,9,10,11,18,19,20,25,26,30 },
                111 => new[] { 0,8,9,17,18,26,27,28,29,30,31,32,33 },
                _ => new[] { 0,0,0,3,34,5,15,16,17,21,21,27,27 }
            };
            var hand = initial.Select(Pick).ToList();
            var indicator = Pick(2);
            var events = new List<VisibleEvent> {
                new VisibleEvent(VisibleEventKind.Start, 0, hand),
                new VisibleEvent(VisibleEventKind.DoraRevealed, -1, new[] {indicator})
            };
            var melds = new List<AiVisibleMeld>();
            var indicators = new List<TileId> { indicator };
            var river = new List<AiVisibleDiscard>();
            var empty = Array.Empty<TileId>();
            TileId? drawn = null;
            int draws = 0;
            void Draw(int seat, int type = -1)
            {
                if (seat == 0)
                {
                    drawn = Pick(type);
                    hand.Add(drawn.Value);
                }
                events.Add(new VisibleEvent(draws++ == 0 ? VisibleEventKind.DealerDraw : VisibleEventKind.Draw,
                    seat, seat == 0 ? new[] {drawn!.Value} : empty));
            }
            void Cut(int seat, int type = -1)
            {
                var tile = seat == 0 ? drawn!.Value : Pick(type);
                if (seat == 0) { hand.Remove(tile); drawn = null; }
                river.Add(new AiVisibleDiscard(seat, tile));
                events.Add(new VisibleEvent(VisibleEventKind.Discard, seat, new[] {tile}, tsumogiri: true));
            }
            bool accepted = id is 102 or 103 or 104 or 105 or 116 or 117 or 120 or 121;
            if (dealer == 3)
            {
                Draw(3);
                Cut(3, id is 108 or 122 or 123 ? 34 : id == 109 ? 0 : id == 125 ? 27 : 22);
                if (id is 122 or 123 or 125)
                {
                    var group = new[] { river[0].Tile, hand[0], hand[1] };
                    if (id == 122) { group[1] = hand[4]; group[2] = hand[5]; }
                    if (id == 123) { group[1] = hand[2]; group[2] = hand[3]; }
                    river.Clear();
                    melds.Add(new AiVisibleMeld(0, group));
                    hand.Remove(group[1]);
                    hand.Remove(group[2]);
                    events.Add(new VisibleEvent(id == 122 ? VisibleEventKind.Chi : VisibleEventKind.Pon, 0, group, 3));
                    if (id == 125)
                    {
                        var discard = hand.Last();
                        hand.Remove(discard);
                        events.Add(new VisibleEvent(VisibleEventKind.Discard, 0, new[] { discard }));
                        river.Add(new AiVisibleDiscard(0, discard));
                        for (int seat = 1; seat < 4; seat++) { Draw(seat); Cut(seat, seat); }
                        Draw(0, 27);
                    }
                }
            }
            else if (id == 124)
            {
                Draw(0, 27);
                var quad = hand.Take(4).ToArray();
                hand.RemoveRange(0, 4);
                melds.Add(new AiVisibleMeld(0, quad));
                events.Add(new VisibleEvent(VisibleEventKind.ClosedKan, 0, quad));
                indicators.Add(Pick(31));
                events.Add(new VisibleEvent(VisibleEventKind.DoraRevealed, -1, new[] { indicators[1] }));
                drawn = Pick(23);
                hand.Add(drawn.Value);
                draws++;
                events.Add(new VisibleEvent(VisibleEventKind.RinshanDraw, 0, new[] { drawn.Value }));
            }
            else
            {
                Draw(0, id is 106 or 107 ? 30 : id == 111 ? 1 : id == 112 ? 27 : id == 118 ? 33 : 32);
                if (accepted || id is 113 or 114 or 115)
                {
                    if (accepted) events.Add(new VisibleEvent(VisibleEventKind.RiichiDeclared, 0, empty));
                    Cut(0);
                    if (accepted) events.Add(new VisibleEvent(VisibleEventKind.RiichiAccepted, 0, empty));
                    Draw(1);
                    Cut(1, id is 103 or 104 or 113 or 114 or 115 ? 27 : 28);
                    if (id is 104 or 105 or 114 or 115 or 116 or 117 or 120 or 121)
                    {
                        Draw(2);
                        Cut(2, id is 104 or 114 ? 27 : 29);
                    }
                    if (id is 105 or 115 or 116 or 117 or 120 or 121)
                    {
                        Draw(3);
                        Cut(3, 30);
                        Draw(0, id >= 120 ? 0 : id == 116 ? 24 : id == 117 ? 23 : 36);
                    }
                }
            }
            bool discardWindow = drawn.HasValue || id is 122 or 123;
            var actions = discardWindow
                ? hand.Where(t => !accepted || t == drawn).Select(t => new LegalActionOption(LegalActionKind.Discard,0,t)).ToList()
                : new List<LegalActionOption> { new LegalActionOption(LegalActionKind.Pass,0) };
            if (id is 100 or 101) actions.Add(new LegalActionOption(LegalActionKind.Riichi,0,drawn));
            if (id is 106 or 107)
                foreach (var group in hand.GroupBy(ModelTileMapping.FromTile).Where(g => g.Count() == 4))
                    actions.Add(new LegalActionOption(LegalActionKind.Kan,0,group.First(),"kan",group.ToArray()));
            var key = new DecisionKey("ref", 0, "choice");
            var start = id == 118 ? new long[] { 900, 110000, 29000, 30000 } : new long[] { 25000,25000,25000,25000 };
            var scores = (long[])start.Clone();
            if (accepted) scores[0] -= 1000;
            var phase = discardWindow ? RoundPhase.Discard : RoundPhase.ResponseWindow;
            var o = new AiObservation("s", key, 0, 0, 100, phase, dealer, id == 119 ? 3 : 1, 0, id == 118 ? 14 : 0, accepted ? 1 : 0, 70 - draws,
                hand, drawn, melds, melds, river, indicators, scores, actions);
            return (new SeatFrame(o, new VisibleHistory("s", key, 0, 0, 100, phase, start, 0, events)), stage);
        }
    }
}
