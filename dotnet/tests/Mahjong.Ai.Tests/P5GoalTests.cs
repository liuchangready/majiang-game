using System;
using System.Linq;
using System.Threading;
using Mahjong.Domain;
using Xunit;

namespace Mahjong.Ai.Tests
{
    public sealed class P5GoalTests
    {
        private static CancellationToken Token => TestContext.Current.CancellationToken;

        private sealed class Runner : IModelRunner
        {
            public string ModelSha256 => Local1300V4Encoder.ModelSha256;
            public int First, Second, Third = -1;
            public float Alternative;
            public int Calls;

            public void Run(ReadOnlySpan<float> observation, ReadOnlySpan<bool> mask, Span<float> scores, CancellationToken token)
            {
                Calls++;
                for (int i = 0; i < 46; i++)
                    scores[i] = !mask[i] ? float.NegativeInfinity :
                        i == First ? 1 : i == Second || i == Third ? Alternative : -5;
            }
        }

        private static BaselineDiagnostic Score(SeatFrame frame, int first, int second, float alternative = 0.97f, int third = -1)
        {
            var runner = new Runner { First = first, Second = second, Alternative = alternative, Third = third };
            return Local1300V4Encoder.DiagnoseBaseline(frame, runner, Token);
        }

        private static GoalDecision Pick(GoalStrategyContext c, BaselineDiagnostic b) =>
            GoalStrategy.Evaluate(c, b, _ => 1, Token);

        [Theory]
        [InlineData(AiShuffleTarget.ChinitsuMan, 1, 10)]
        [InlineData(AiShuffleTarget.ChinitsuPin, 10, 1)]
        [InlineData(AiShuffleTarget.ChinitsuSou, 19, 1)]
        [InlineData(AiShuffleTarget.Daisangen, 31, 10)]
        [InlineData(AiShuffleTarget.Daisuushii, 27, 10)]
        [InlineData(AiShuffleTarget.Kokushi, 32, 10)]
        public void SixTargetsUseOriginalEntityAndLeaveBaselineIntact(AiShuffleTarget target, int first, int second)
        {
            var frame = P5GoalCases.Discard();
            var runner = new Runner { First = first, Second = second, Alternative = 0.97f };
            var b = Local1300V4Encoder.DiagnoseBaseline(frame, runner, Token);
            var scores = b.Primary!.Scores.ToArray();
            var mask = b.Primary.Mask.ToArray();
            Assert.Same(b.Action, Pick(new GoalStrategyContext(frame, target), b).Action);
            var result = Pick(new GoalStrategyContext(frame, target, 0.05), b);
            Assert.Equal(GoalDecisionReason.Reranked, result.Reason);
            Assert.Equal(second, ModelTileMapping.DiscardSlot(result.Action.Tile!.Value));
            Assert.Same(frame.Observation.LegalActions[result.CandidateIndex], result.Action);
            Assert.Equal(1d - (double)0.97f, result.LossQ);
            Assert.Equal(first, b.Primary.BestSlot);
            Assert.Equal(scores, b.Primary.Scores);
            Assert.Equal(mask, b.Primary.Mask);
            Assert.Equal(1, runner.Calls);
        }

        [Theory]
        [InlineData(0, 1f, 1)]
        [InlineData(0.05, 1f, 10)]
        [InlineData(0.125, 0.875f, 1)]
        [InlineData(0.05, 0.92f, 1)]
        [InlineData(0.125, 0.9f, 10)]
        public void OnlyStrictImprovementAndLowestTiedSlotWin(double budget, float q, int expected)
        {
            var frame = P5GoalCases.Discard();
            var b = Score(frame, 1, 19, q, 10);
            var result = Pick(new GoalStrategyContext(frame, AiShuffleTarget.ChinitsuMan, budget), b);
            Assert.Equal(expected, ModelTileMapping.DiscardSlot(result.Action.Tile!.Value));
            if (expected == 1)
                Assert.Equal(budget == 0 ? GoalDecisionReason.ZeroBudget : GoalDecisionReason.BudgetExceeded, result.Reason);
        }

        [Fact]
        public void CannotBreakTenpaiToKeepAnHonor()
        {
            var f = P5GoalCases.Discard(protectShape: true);
            var b = Score(f, 31, 10);
            var cuts = HandAnalyzer.Analyze(f, Token).DiscardCandidates;
            Assert.Equal(0, cuts[b.CandidateIndex].Shanten.Standard);
            Assert.True(cuts[4].Shanten.Standard > 0);
            var result = Pick(new GoalStrategyContext(f, AiShuffleTarget.Daisangen, 0.05), b);
            Assert.Same(b.Action, result.Action);
            Assert.Equal(GoalDecisionReason.ShantenProtected, result.Reason);
        }

        [Theory]
        [InlineData(true, 41, AiShuffleTarget.Daisangen)]
        [InlineData(false, 38, AiShuffleTarget.ChinitsuMan)]
        public void ResponsesRequireCompleteAuthorizedFollowUp(bool pon, int slot, AiShuffleTarget goal)
        {
            var f = P5GoalCases.Response(pon);
            var b = Score(f, 45, slot);
            Assert.Equal(LegalActionKind.Pass, b.Action.Kind);
            var facts = P5GoalCases.AllowedCuts(f);
            Assert.Equal(GoalDecisionReason.MissingAnalysis, Pick(new GoalStrategyContext(f, goal, 0, 0.05), b).Reason);
            Assert.Same(b.Action, Pick(new GoalStrategyContext(f, goal, 1, 0, facts), b).Action);
            var context = new GoalStrategyContext(f, goal, 0, 0.05, facts);
            facts.Clear();
            var result = Pick(context, b);
            Assert.Equal(GoalDecisionReason.Reranked, result.Reason);
            Assert.Same(f.Observation.LegalActions[0], result.Action);
            Assert.Equal(13, f.Observation.MyHandTileIds.Count);
            Assert.Empty(f.Observation.MyMelds);
        }

        [Fact]
        public void CannotRewardAnIncompatibleMeld()
        {
            var f = P5GoalCases.Response(false);
            var b = Score(f, 45, 38);
            var c = new GoalStrategyContext(f, AiShuffleTarget.ChinitsuPin, 0, 1, P5GoalCases.AllowedCuts(f));
            Assert.Same(b.Action, Pick(c, b).Action);
        }

        [Fact]
        public void OnlyUseSuppliedPhysicalDiscardsForCallEstimate()
        {
            var f = P5GoalCases.Response(false);
            var b = Score(f, 45, 38);
            var facts = P5GoalCases.AllowedCuts(f);
            var call = f.Observation.LegalActions[0];
            facts[call] = new[] { f.Observation.MyHandTileIds[6] };
            Assert.Same(b.Action, Pick(new GoalStrategyContext(f, AiShuffleTarget.ChinitsuMan, 0, 1, facts), b).Action);
            facts[call] = new[] { call.Tiles[1] };
            Assert.Throws<ArgumentException>(() => new GoalStrategyContext(f, AiShuffleTarget.ChinitsuMan, 0, 1, facts));
            Assert.Throws<ArgumentException>(() => new GoalStrategyContext(f, AiShuffleTarget.ChinitsuMan, 0, 1,
                P5GoalCases.AllowedCuts(P5GoalCases.Response(false))));
        }

        [Theory]
        [InlineData(900)]
        [InlineData(901)]
        [InlineData(902)]
        [InlineData(915)]
        public void NeverRedirectsRiichiKanOrLastPass(int id)
        {
            var f = P4DecisionCases.Make(id).Frame;
            var b = Score(f, 42, 37);
            Assert.Same(b.Action, Pick(new GoalStrategyContext(f, AiShuffleTarget.Kokushi, 99, 99), b).Action);
        }

        [Fact]
        public void ProtectsWinCandidateEvenWhenModelPrefersPass()
        {
            var f = P5GoalCases.Response(true, true);
            var b = Score(f, 45, 41);
            Assert.Equal(LegalActionKind.Pass, b.Action.Kind);
            var c = new GoalStrategyContext(f, AiShuffleTarget.Daisangen, 0, 1, P5GoalCases.AllowedCuts(f));
            Assert.Equal(GoalDecisionReason.WinAvailable, Pick(c, b).Reason);
        }

        [Fact]
        public void LockedAndInfeasibleTargetsPreserveOriginal()
        {
            var f = P5GoalCases.Discard(locked: true);
            var c = new GoalStrategyContext(f, AiShuffleTarget.ChinitsuMan, 1);
            Assert.Equal(GoalDecisionReason.RiichiLocked, Pick(c, Score(f, 1, 10)).Reason);
            var open = P4DecisionCases.Make(122).Frame;
            var disabled = new GoalStrategyContext(open, AiShuffleTarget.Kokushi, 1);
            Assert.Equal(GoalDecisionReason.Infeasible, Pick(disabled, Score(open, 9, 10)).Reason);
        }

        [Fact]
        public void OnlyConfirmedOwnerCanSupplyPreparationTarget()
        {
            var f = P5GoalCases.Discard();
            var b = Score(f, 1, 10);
            AiCheatView View(bool confirmed, int seat = 0, string session = "seat", string round = "goal") =>
                new AiCheatView(preparation: new AiShufflePreparationFacts("goal", AiShufflePreparationStatus.Generating,
                    0, 100, 50, confirmed, new AiShuffleSelectionFacts(AiShuffleTarget.ChinitsuMan), 0, 0),
                    scope: new AiPrivateFactScope(seat, session, round));
            Assert.Equal(GoalDecisionReason.NoTarget, Pick(GoalStrategyContext.FromPreparation(f, View(false), 1), b).Reason);
            Assert.Equal(GoalDecisionReason.Reranked, Pick(GoalStrategyContext.FromPreparation(f, View(true), 1), b).Reason);
            Assert.Throws<ArgumentException>(() => GoalStrategyContext.FromPreparation(f, View(true, 1)));
            Assert.Throws<ArgumentException>(() => GoalStrategyContext.FromPreparation(f, View(true, session: "x")));
            Assert.Throws<ArgumentException>(() => GoalStrategyContext.FromPreparation(f, View(true, round: "other")));
        }

        [Theory]
        [InlineData(double.NaN)]
        [InlineData(double.PositiveInfinity)]
        [InlineData(-1)]
        public void RejectsInvalidBudgets(double value)
        {
            var f = P5GoalCases.Discard();
            Assert.Throws<ArgumentOutOfRangeException>(() => new GoalStrategyContext(f, null, value));
            Assert.Throws<ArgumentOutOfRangeException>(() => new GoalStrategyContext(f, null, 0, value));
        }

        [Fact]
        public void CannotPublishAfterControlChangesOrExpiryEvenWithBudgetOff()
        {
            var f = P5GoalCases.Discard();
            var c = new GoalStrategyContext(f, null);
            var b = Score(f, 1, 10);
            Assert.Throws<ArgumentException>(() => Pick(new GoalStrategyContext(P5GoalCases.Discard(), null), b));
            int checks = 0;
            Assert.Throws<OperationCanceledException>(() => GoalStrategy.Evaluate(c, b, _ => ++checks == 1 ? 1 : null, Token));
            Assert.Equal(2, checks);
            Assert.Throws<OperationCanceledException>(() => GoalStrategy.Evaluate(c, b, _ => 100, Token));
            Assert.Throws<OperationCanceledException>(() => GoalStrategy.Evaluate(c, b, _ => 0, new CancellationToken(true)));
        }
    }
}
