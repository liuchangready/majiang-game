using System;
using System.Collections.Generic;
using System.Linq;
using Mahjong.Domain;

namespace Mahjong.Ai.Tests
{
    // Explicit host subsets for exercising the real model's second stage,
    // response actions and resolved entity preferences.
    internal static class P4DecisionCases
    {
        internal static (SeatFrame Frame, EncoderStage Stage) Make(int id)
        {
            if (id < 0) throw new ArgumentOutOfRangeException(nameof(id));
            if (id < 16) return (P31OpenRound.Make(id % 4, (id & 4) == 0, id < 8), EncoderStage.Normal);
            if (id is >= 100 and <= 125) return P33ReferenceRound.Make(id);
            if (id is >= 200 and <= 462 or >= 95000 and < 95048)
                return (P34CoverageRound.Make(id), EncoderStage.Normal);
            if (id == 915) return (P34CoverageRound.LastDiscard(), EncoderStage.Normal);
            if (id >= 1000) return (P3SyntheticRound.Create(id), EncoderStage.Normal);

            int basis = id switch
            {
                900 => 100, 901 or 902 => 106, 903 => 112, 904 => 113,
                905 or 906 or 907 or 908 => 108, 909 => 109, 910 => 125,
                911 => 111, 912 => 124, 913 => 105, 914 => 120,
                _ => throw new ArgumentOutOfRangeException(nameof(id))
            };
            var (frame, _) = P33ReferenceRound.Make(basis);
            var o = frame.Observation;
            var actions = new List<LegalActionOption>();
            var facts = new List<BasicCandidateFacts>();
            TileId? called = null;
            if (id == 900) actions.AddRange(o.LegalActions.Where(a => a.Kind == LegalActionKind.Riichi));
            else if (id is 901 or 902)
            {
                actions.AddRange(o.LegalActions.Where(a => a.Kind == LegalActionKind.Kan).Take(id == 901 ? 2 : 1));
                foreach (var a in actions) facts.Add(new BasicCandidateFacts(a, BasicKanKind.Closed));
            }
            else if (id is 903 or 912) actions.Add(new LegalActionOption(LegalActionKind.Tsumo, 0));
            else if (id == 904) actions.Add(new LegalActionOption(LegalActionKind.Ron, 0));
            else if (id is >= 905 and <= 909)
            {
                called = o.VisibleDiscards.Last().Tile;
                TileId[] set;
                if (id <= 907)
                {
                    int low = 4 - (id - 905);
                    set = Enumerable.Range(low, 3).Where(t => t != 4)
                        .Select(t => o.MyHandTileIds.First(v => ModelTileMapping.FromTile(v) == t)).ToArray();
                }
                else set = o.MyHandTileIds.Where(t => t.SameType(called.Value)).ToArray();
                var kind = id == 909 ? LegalActionKind.Kan : id == 908 ? LegalActionKind.Pon : LegalActionKind.Chi;
                actions.Add(new LegalActionOption(kind, 0, called, "claim", new[] {called.Value}.Concat(set).ToArray()));
                if (id == 909) facts.Add(new BasicCandidateFacts(actions[0], BasicKanKind.Open));
            }
            else if (id is 910 or 914)
            {
                var tile = o.MyDrawnTileId!.Value;
                var rest = id == 910 ? o.MyMelds[0].Tiles : o.MyHandTileIds.Where(t => t != tile && t.SameType(tile)).ToArray();
                actions.Add(new LegalActionOption(LegalActionKind.Kan, 0, tile, "kan", new[] {tile}.Concat(rest).ToArray()));
                facts.Add(new BasicCandidateFacts(actions[0], id == 910 ? BasicKanKind.Added : BasicKanKind.Closed));
            }
            else actions.AddRange(o.LegalActions);
            var limited = new AiObservation(o.SessionId, o.DecisionKey, o.ControlEpoch, o.StateVersion,
                o.DecisionDeadlineMillis, o.Phase, o.DealerSeat, o.RoundWind, o.RoundNumber, o.HonbaSticks,
                o.RiichiSticks, o.RemainingWallCount, o.MyHandTileIds, o.MyDrawnTileId, o.MyMelds,
                o.VisibleMelds, o.VisibleDiscards, o.VisibleDoraIndicators, o.Scores, actions,
                new BasicAiContext(o.Seat, id is 913 or 914, called, facts));
            return (new SeatFrame(limited, frame.History), EncoderStage.Normal);
        }
    }
}
