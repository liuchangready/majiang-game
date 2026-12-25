using System;
using System.Collections.Generic;
using System.Linq;
using Mahjong.Domain;

namespace Mahjong.Ai.Tests
{
    internal static class P31OpenRound
    {
        // Same open hand with an east (value) or one-man (non-value) pon.
        internal static SeatFrame Make(int distance, bool valuePon, bool beforeDiscard)
        {
            var copies = new int[34];
            TileId Pick(int t) => ModelTileMapping.ToTile(t, copies[t]++);
            var types = distance switch
            {
                0 => new[] { 18,19,20,12,13,14,21,22,28,28 },
                1 => new[] { 18,19,20,12,13,14,21,22,28,32 },
                2 => new[] { 18,19,20,12,13,14,21,30,28,32 },
                3 => new[] { 18,19,20,12,13,9,21,30,28,32 },
                _ => throw new ArgumentOutOfRangeException(nameof(distance))
            };
            var hand = types.Select(Pick).ToList();
            var discard = Pick(33);
            hand.Add(discard);
            int pon = valuePon ? 27 : 0;
            var group = new[] { Pick(pon), Pick(pon), Pick(pon) };
            var indicator = Pick(2);
            var melds = new[] { new AiVisibleMeld(0, group) };
            var key = new DecisionKey("open", 0, "choice");
            var events = new List<VisibleEvent> {
                new VisibleEvent(VisibleEventKind.Start, 0, hand.Concat(group.Skip(1)).ToArray()),
                new VisibleEvent(VisibleEventKind.DoraRevealed,-1,new[] { indicator }),
                new VisibleEvent(VisibleEventKind.DealerDraw, 3, Array.Empty<TileId>()),
                new VisibleEvent(VisibleEventKind.Discard,3,new[] {group[0]},tsumogiri:true),
                new VisibleEvent(VisibleEventKind.Pon,0,group,3)
            };
            var river = new List<AiVisibleDiscard>();
            var phase = RoundPhase.Discard;
            if (!beforeDiscard)
            {
                hand.Remove(discard);
                events.Add(new VisibleEvent(VisibleEventKind.Discard,0,new[] {discard}));
                events.Add(new VisibleEvent(VisibleEventKind.Draw,1,Array.Empty<TileId>()));
                var target = Pick(28);
                events.Add(new VisibleEvent(VisibleEventKind.Discard,1,new[] {target},tsumogiri:true));
                river.Add(new AiVisibleDiscard(0,discard));
                river.Add(new AiVisibleDiscard(1,target));
                phase = RoundPhase.ResponseWindow;
            }
            var actions = beforeDiscard
                ? hand.Select(t => new LegalActionOption(LegalActionKind.Discard,0,t)).ToArray()
                : new[] {new LegalActionOption(LegalActionKind.Pass,0)};
            var scores = new long[] { 25000,25000,25000,25000 };
            var o = new AiObservation("s",key,0,0,100,phase,3,1,0,0,0,beforeDiscard ? 69 : 68,
                hand,null,melds,melds,river,new[] {indicator},scores,actions);
            return new SeatFrame(o,new VisibleHistory("s",key,0,0,100,phase,scores,0,events));
        }
    }
}
