using System;
using System.Collections.Generic;
using System.Linq;
using Mahjong.Domain;

namespace Mahjong.Ai.Tests
{
    internal static class P5GoalCases
    {
        internal static SeatFrame Discard(bool win = false, bool locked = false, bool protectShape = false)
        {
            int[] types = protectShape
                ? new[] { 0,1,2,9,10,11,18,19,20,21,22,23,32,31 }
                : new[] { 1,4,7,10,13,16,19,22,25,27,28,29,31,32 };
            return Create(types, null, win, locked);
        }

        internal static SeatFrame Response(bool pon, bool win = false)
        {
            if (pon) return Create(new[] { 31,31,0,1,2,3,4,5,9,10,11,18,29 }, 31, win, false);
            return Create(new[] { 5,6,2,3,4,4,9,10,11,18,19,20,31 }, 34, win, false);
        }

        internal static SeatFrame Create(int[] types, int? claim = null, bool win = false, bool locked = false)
        {
            var copies = new int[34];
            TileId Pick(int type) => type == 34 ? ModelTileMapping.ToTile(4, 3)
                : ModelTileMapping.ToTile(type, copies[type]++);
            var hand = types.Select(Pick).ToArray();
            var marker = Pick(26);
            var events = new List<VisibleEvent>
            {
                new VisibleEvent(VisibleEventKind.Start, 0, hand.Take(13).ToArray()),
                new VisibleEvent(VisibleEventKind.DoraRevealed, -1, new[] { marker })
            };
            var actions = new List<LegalActionOption>();
            var discards = new List<AiVisibleDiscard>();
            TileId? drawn = null, called = null;
            if (claim.HasValue)
            {
                called = Pick(claim.Value);
                events.Add(new VisibleEvent(VisibleEventKind.DealerDraw, 3, Array.Empty<TileId>()));
                events.Add(new VisibleEvent(VisibleEventKind.Discard, 3, new[] { called.Value }, tsumogiri: true));
                discards.Add(new AiVisibleDiscard(3, called.Value));
                var kind = claim is >= 27 and <= 33 ? LegalActionKind.Pon : LegalActionKind.Chi;
                actions.Add(new LegalActionOption(kind, 0, called, "claim", new[] { called.Value, hand[0], hand[1] }));
                actions.Add(new LegalActionOption(LegalActionKind.Pass, 0));
                if (win) actions.Add(new LegalActionOption(LegalActionKind.Ron, 0));
            }
            else
            {
                drawn = hand[13];
                events.Add(new VisibleEvent(VisibleEventKind.DealerDraw, 0, new[] { drawn.Value }));
                actions.AddRange(hand.Select(t => new LegalActionOption(LegalActionKind.Discard, 0, t)));
                if (win) actions.Add(new LegalActionOption(LegalActionKind.Tsumo, 0));
            }

            var key = new DecisionKey("goal", 0, "decision");
            var scores = new long[] { 25000,25000,25000,25000 };
            var phase = claim.HasValue ? RoundPhase.ResponseWindow : RoundPhase.Discard;
            var o = new AiObservation("seat", key, 1, 2, 100, phase, claim.HasValue ? 3 : 0, 1, 0, 0, 0, 69,
                hand, drawn, Array.Empty<AiVisibleMeld>(), Array.Empty<AiVisibleMeld>(), discards, new[] { marker },
                scores, actions, new BasicAiContext(0, locked, called, Array.Empty<BasicCandidateFacts>()));
            return new SeatFrame(o, new VisibleHistory("seat", key, 1, 2, 100, phase, scores, 0, events));
        }

        internal static Dictionary<LegalActionOption, IReadOnlyList<TileId>> AllowedCuts(SeatFrame frame)
        {
            var o = frame.Observation;
            return new Dictionary<LegalActionOption, IReadOnlyList<TileId>>
            {
                [o.LegalActions[0]] = o.MyHandTileIds.Skip(2).Where(t => ModelTileMapping.FromTile(t) != 4 ||
                    o.LegalActions[0].Kind == LegalActionKind.Pon).ToArray()
            };
        }
    }
}
