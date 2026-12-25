using System;
using System.Linq;
using System.Collections.Generic;
using System.Threading;
using Mahjong.Domain;
using Xunit;

namespace Mahjong.Ai.Tests
{
    public sealed class P52TargetTests
    {
        private static CancellationToken Token => TestContext.Current.CancellationToken;

        private sealed class Runner : IModelRunner
        {
            public string ModelSha256 => Local1300V4Encoder.ModelSha256;
            public int Best, Second;
            public float Loss = 0.3f;
            public void Run(ReadOnlySpan<float> obs, ReadOnlySpan<bool> mask, Span<float> q, CancellationToken token)
            {
                for (int i = 0; i < mask.Length; i++)
                    q[i] = !mask[i] ? float.NegativeInfinity : i == Best ? 0 : i == Second ? -Loss : -10;
            }
        }

        private static GoalDecision Pick(SeatFrame frame, AiShuffleTarget target, int first, int next,
            double limit = 1.5, float loss = 0.3f, bool followUps = false)
        {
            var b = Local1300V4Encoder.DiagnoseBaseline(frame, new Runner { Best = first, Second = next, Loss = loss }, Token);
            var context = new GoalStrategyContext(frame, target, limit, limit,
                followUps ? P5GoalCases.AllowedCuts(frame) : null, GoalPolicy.ByTarget);
            return GoalStrategy.Evaluate(context, b, _ => 0, Token);
        }

        private static int? Distance(AiShuffleTarget target, int[] types, params int[] publicTiles)
        {
            var hand = new int[34];
            foreach (int t in types) hand[t]++;
            var visible = (int[])hand.Clone();
            foreach (int t in publicTiles) visible[t]++;
            var fixedCounts = new int[34];
            var goals = GoalAnalyzer.AnalyzeShape(visible, hand, fixedCounts, Array.Empty<AiVisibleMeld>());
            return HandAnalyzer.TargetShanten(target, GoalStrategy.Distance(goals, target), visible, hand, fixedCounts, 0, Token);
        }

        [Theory]
        [InlineData(AiShuffleTarget.Daisuushii)]
        [InlineData(AiShuffleTarget.Daisangen)]
        public void HonorDistanceMatchesCompleteHandEnumeration(AiShuffleTarget goal)
        {
            int first = goal == AiShuffleTarget.Daisuushii ? 27 : 31;
            int end = first == 27 ? 31 : 34;
            var random = new Random(43052 + first);
            for (int sample = 0; sample < 64; sample++)
            {
                Token.ThrowIfCancellationRequested();
                var deck = Enumerable.Range(0, 136).OrderBy(_ => random.Next()).Select(i => i / 4).ToArray();
                var hand = deck.Take(13).ToArray();
                var seen = deck.Skip(13).Take(sample).ToArray();
                var held = Enumerable.Range(0, 34).Select(t => hand.Count(x => x == t)).ToArray();
                var available = Enumerable.Range(0, 34).Select(t => 4 - seen.Count(x => x == t)).ToArray();
                var full = new int[34];
                for (int t = first; t < end; t++) full[t] = 3;
                int? expected = null;
                void Score()
                {
                    int missing = 0;
                    for (int t = 0; t < 34; t++)
                    {
                        if (full[t] > available[t]) return;
                        missing += Math.Max(0, full[t] - held[t]);
                    }
                    expected = Math.Min(expected ?? 99, missing - 1);
                }
                for (int pair = 0; pair < 34; pair++)
                {
                    full[pair] += 2;
                    if (first == 27) Score();
                    else for (int set = 0; set < 34; set++)
                    {
                        full[set] += 3;
                        Score();
                        full[set] -= 3;
                        if (set >= 27 || set % 9 > 6) continue;
                        full[set]++; full[set + 1]++; full[set + 2]++;
                        Score();
                        full[set]--; full[set + 1]--; full[set + 2]--;
                    }
                    full[pair] -= 2;
                }
                Assert.Equal(expected, Distance(goal, hand, seen));
            }
        }

        [Fact]
        public void FourWindsStillNeedAPairAndCannotUseAFifthCopy()
        {
            var types = new[] { 27,27,27,28,28,28,29,29,29,30,30,30,0 };
            Assert.Equal(0, Distance(AiShuffleTarget.Daisuushii, types));
            Assert.Equal(1, Distance(AiShuffleTarget.Daisuushii, types, 0,0,0));
            types[12] = 27;
            Assert.Equal(1, Distance(AiShuffleTarget.Daisuushii, types));
        }

        [Fact]
        public void DragonsReserveTheFourthSetAndAnIndependentPair()
        {
            var types = new[] { 31,31,31,32,32,32,33,33,33,0,0,0,0 };
            Assert.Equal(1, Distance(AiShuffleTarget.Daisangen, types));
            types[12] = 9;
            Assert.Equal(0, Distance(AiShuffleTarget.Daisangen, types));
            Assert.Null(Distance(AiShuffleTarget.Daisangen,
                new[] { 31,31,32,32,32,33,33,33,0,0,0,9,9 }, 31,31));
        }

        [Theory]
        [InlineData(AiShuffleTarget.ChinitsuMan, 0)]
        [InlineData(AiShuffleTarget.ChinitsuPin, 9)]
        [InlineData(AiShuffleTarget.ChinitsuSou, 18)]
        public void FlushChecksOnlyOneSuitAndIncludesSevenPairs(AiShuffleTarget target, int start)
        {
            var types = new[] { 0,0,0,0,2,2,4,4,6,6,8,8,1 }.Select(t => t + start).ToArray();
            Assert.Equal(0, Distance(target, types));
            Assert.Null(Distance(target, Enumerable.Range(0, 13).Select(t => 27 + t / 2).ToArray(),
                Enumerable.Range(start, 9).SelectMany(t => Enumerable.Repeat(t, 4)).ToArray()));
        }

        [Fact]
        public void OrphansKeepDistinctTerminalsAndPairUnderTheExplicitPolicyOnly()
        {
            var f = P5GoalCases.Create(new[] { 0,8,9,17,18,26,27,28,29,30,31,32,0,1 });
            var result = Pick(f, AiShuffleTarget.Kokushi, 0, 1);
            Assert.Equal(GoalDecisionReason.Reranked, result.Reason);
            Assert.Equal(1, ModelTileMapping.FromTile(result.Action.Tile!.Value));
            Assert.Equal(GoalDecisionReason.ZeroBudget, Pick(f, AiShuffleTarget.Kokushi, 0, 1, 0).Reason);
            Assert.Equal(GoalDecisionReason.BudgetExceeded, Pick(f, AiShuffleTarget.Kokushi, 0, 1, 2, 1.5f).Reason);
        }

        [Theory]
        [InlineData(true)]
        [InlineData(false)]
        public void HonorsAcceptAnImprovingPonOnlyWithAuthorizedCuts(bool winds)
        {
            var f = winds ? P5GoalCases.Create(new[] { 27,27,28,28,28,29,29,30,30,9,9,17,32 }, 27)
                : P5GoalCases.Create(new[] { 31,31,32,32,32,33,33,0,1,2,9,9,17 }, 31);
            var goal = winds ? AiShuffleTarget.Daisuushii : AiShuffleTarget.Daisangen;
            Assert.Equal(GoalDecisionReason.MissingAnalysis, Pick(f, goal, 45, 41).Reason);
            var result = Pick(f, goal, 45, 41, followUps: true);
            Assert.Equal(GoalDecisionReason.Reranked, result.Reason);
            Assert.Equal(LegalActionKind.Pon, result.Action.Kind);
        }

        [Fact]
        public void OrphansMayDeclineACompetingPon()
        {
            var f = P5GoalCases.Create(new[] { 27,27,0,8,9,17,18,26,28,29,30,31,32 }, 27);
            var result = Pick(f, AiShuffleTarget.Kokushi, 41, 45, followUps: true);
            Assert.Equal(GoalDecisionReason.Reranked, result.Reason);
            Assert.Equal(LegalActionKind.Pass, result.Action.Kind);
        }

        [Fact]
        public void OffSuitCallCannotRedirectAFlush()
        {
            var f = P5GoalCases.Create(new[] { 5,6,9,10,11,12,13,14,15,16,17,28,31 }, 34);
            var result = Pick(f, AiShuffleTarget.ChinitsuPin, 45, 38, followUps: true);
            Assert.Equal(LegalActionKind.Pass, result.Action.Kind);
        }

        [Theory]
        [InlineData(4, true)]
        [InlineData(60, false)]
        public void StopsChasingDistantOrphansAfterRiichiOrLateInTheRound(int turns, bool threat)
        {
            var origin = P5GoalCases.Create(new[] { 0,8,9,17,18,26,27,28,29,30,0,3,5,1 });
            var o = origin.Observation;
            var events = origin.History.Events.Take(2).ToList();
            var river = new List<AiVisibleDiscard>();
            var unused = Enumerable.Range(0,136).Select(i => new TileId(i))
                .Where(t => t.IsNumberTile && t.Rank > 1 && t.Rank < 9)
                .Except(o.MyHandTileIds).ToArray();
            for (int i = 0; i < turns; i++)
            {
                int seat = i % 4;
                var tile = unused[i];
                events.Add(new VisibleEvent(i == 0 ? VisibleEventKind.DealerDraw : VisibleEventKind.Draw,
                    seat, seat == 0 ? new[] { tile } : Array.Empty<TileId>()));
                bool declares = threat && i == 1;
                if (declares) events.Add(new VisibleEvent(VisibleEventKind.RiichiDeclared, seat, Array.Empty<TileId>()));
                events.Add(new VisibleEvent(VisibleEventKind.Discard, seat, new[] { tile }, tsumogiri:true));
                river.Add(new AiVisibleDiscard(seat, tile, declares));
                if (declares) events.Add(new VisibleEvent(VisibleEventKind.RiichiAccepted, seat, Array.Empty<TileId>()));
            }
            events.Add(new VisibleEvent(VisibleEventKind.Draw, 0, new[] { o.MyDrawnTileId!.Value }));
            var scores = o.Scores.ToArray();
            if (threat) scores[1] -= 1000;
            var current = new AiObservation(o.SessionId, o.DecisionKey, 1, 100, 100, o.Phase,
                0, 1, 0, 0, threat ? 1 : 0, 69 - turns, o.MyHandTileIds, o.MyDrawnTileId,
                o.MyMelds, o.VisibleMelds, river, o.VisibleDoraIndicators, scores, o.LegalActions);
            var frame = new SeatFrame(current, new VisibleHistory(o.SessionId, o.DecisionKey, 1, 100, 100,
                o.Phase, o.Scores, 0, events));
            var result = Pick(frame, AiShuffleTarget.Kokushi, 0, 1);
            Assert.Equal(GoalDecisionReason.LateOrThreatened, result.Reason);
            Assert.Same(result.Baseline.Action, result.Action);
        }

        [Fact]
        public void AbandonsDistantTargetsAndProtectsWinAndRiichi()
        {
            Assert.Equal(GoalDecisionReason.TargetTooFar, Pick(P5GoalCases.Discard(), AiShuffleTarget.Daisuushii, 27, 1).Reason);
            Assert.Equal(GoalDecisionReason.WinAvailable, Pick(P5GoalCases.Discard(true), AiShuffleTarget.Kokushi, 27, 1).Reason);
            Assert.Equal(GoalDecisionReason.RiichiLocked, Pick(P5GoalCases.Discard(locked:true), AiShuffleTarget.Kokushi, 27, 1).Reason);
        }
    }
}
