using System;
using System.Collections.Generic;
using System.Linq;
using Mahjong.Domain;

namespace Mahjong.Ai.Tests
{
    internal static class P3SyntheticRound
    {
        // Fixed arithmetic ensures the identical synthetic deck across runtimes.
        internal static SeatFrame Create(int seed, string identity = "local")
        {
            uint state = (uint)seed;
            int[] deck = Enumerable.Range(0, 136).ToArray();
            for (int i = deck.Length - 1; i > 0; i--)
            {
                state = unchecked(state * 1664525u + 1013904223u);
                int j = (int)(state % (i + 1));
                (deck[i], deck[j]) = (deck[j], deck[i]);
            }
            TileId Pick(int i) => ModelTileMapping.ToTile(deck[i] / 4, deck[i] % 4);
            int seat = seed % 4, dealer = seed / 4 % 4, wind = seed / 16 % 2 + 1;
            int discards = 4 * (seed % 17) + (seat - dealer + 4) % 4;
            var hand = Enumerable.Range(0, 13).Select(Pick).ToList();
            var history = new List<VisibleEvent>
            {
                new VisibleEvent(VisibleEventKind.Start, seat, hand),
                new VisibleEvent(VisibleEventKind.DoraRevealed, -1, new[] { Pick(13) })
            };
            var cuts = new List<AiVisibleDiscard>();
            for (int i = 0; i <= discards; i++)
            {
                int actor = (dealer + i) % 4;
                var tile = Pick(14 + i);
                history.Add(new VisibleEvent(i == 0 ? VisibleEventKind.DealerDraw : VisibleEventKind.Draw,
                    actor, actor == seat ? new[] { tile } : Array.Empty<TileId>()));
                if (i == discards) break;
                history.Add(new VisibleEvent(VisibleEventKind.Discard, actor, new[] { tile },
                    tsumogiri: actor == seat || i % 3 != 0));
                cuts.Add(new AiVisibleDiscard(actor, tile));
            }
            var draw = Pick(14 + discards);
            hand.Add(draw);
            var key = new DecisionKey(identity, seat, "window");
            var scores = new long[] { 28000, 28000, 17000, 27000 };
            var o = new AiObservation(identity, key, 1, 2, 1000, RoundPhase.Discard,
                dealer, wind, dealer, seed % 5, 0, 69 - discards, hand, draw,
                Array.Empty<AiVisibleMeld>(), Array.Empty<AiVisibleMeld>(), cuts, new[] { Pick(13) }, scores,
                hand.Select(tile => new LegalActionOption(LegalActionKind.Discard, seat, tile)).ToArray());
            return new SeatFrame(o, new VisibleHistory(identity, key, 1, 2, 1000, RoundPhase.Discard, scores, 0, history));
        }
    }
}
