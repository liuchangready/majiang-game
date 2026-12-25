using System;
using System.Collections.Generic;
using System.Threading;
using Mahjong.Domain;

namespace Mahjong.Ai
{
    public enum GoalDecisionReason
    {
        NoTarget, ZeroBudget, RiichiLocked, WinAvailable, ProtectedAction, Forced,
        Infeasible, MissingAnalysis, NoImprovement, ShantenProtected, BudgetExceeded, Reranked, TargetTooFar, LateOrThreatened
    }

    public sealed class GoalDecision
    {
        internal GoalDecision(BaselineDiagnostic baseline, GoalDecisionReason reason, int index, double loss)
        {
            Baseline = baseline;
            Reason = reason;
            CandidateIndex = index;
            LossQ = loss;
        }

        public BaselineDiagnostic Baseline { get; }
        public GoalDecisionReason Reason { get; }
        public int CandidateIndex { get; }
        public LegalActionOption Action => Baseline.Observation.LegalActions[CandidateIndex];
        public double LossQ { get; }
    }

    /// <summary>Reranks a completed Local1300 baseline without changing its tensors or scores.</summary>
    public static partial class GoalStrategy
    {
        /// <summary>
        /// The host returns its monotonic time for the still-current frame or null
        /// after invalidation. Submission requires a separate authoritative recheck.
        /// </summary>
        public static GoalDecision Evaluate(GoalStrategyContext context, BaselineDiagnostic baseline,
            Func<SeatFrame, long?> currentTime, CancellationToken token = default)
        {
            if (context == null) throw new ArgumentNullException(nameof(context));
            if (baseline == null) throw new ArgumentNullException(nameof(baseline));
            if (currentTime == null) throw new ArgumentNullException(nameof(currentTime));
            if (!ReferenceEquals(context.Frame, baseline.Frame))
                throw new ArgumentException("Baseline belongs to another seat frame.", nameof(baseline));

            void CheckWindow()
            {
                token.ThrowIfCancellationRequested();
                long? now = currentTime(context.Frame);
                if (!now.HasValue || now.Value < 0 || now.Value >= baseline.Observation.DecisionDeadlineMillis)
                    throw new OperationCanceledException("Seat decision expired or was invalidated.", token);
                token.ThrowIfCancellationRequested();
            }

            CheckWindow();
            var result = Choose(context, baseline, token);
            CheckWindow();
            return result;
        }

        private static GoalDecision Choose(GoalStrategyContext context, BaselineDiagnostic baseline, CancellationToken token)
        {
            GoalDecision Keep(GoalDecisionReason reason) => new GoalDecision(baseline, reason, baseline.CandidateIndex, 0);
            if (!context.Target.HasValue) return Keep(GoalDecisionReason.NoTarget);
            var frame = context.Frame;
            var o = frame.Observation;
            var primary = baseline.Primary;
            if (primary == null || baseline.Secondary != null) return Keep(GoalDecisionReason.ProtectedAction);
            foreach (var action in o.LegalActions)
                if (action.Kind is LegalActionKind.Tsumo or LegalActionKind.Ron)
                    return Keep(GoalDecisionReason.WinAvailable);
            if (o.BasicContext?.IsRiichi == true) return Keep(GoalDecisionReason.RiichiLocked);
            foreach (var e in frame.History.Events)
                if (e.Seat == o.Seat && e.Kind is VisibleEventKind.RiichiDeclared or VisibleEventKind.RiichiAccepted)
                    return Keep(GoalDecisionReason.RiichiLocked);

            int best = primary.BestSlot;
            bool discard = best <= 36;
            bool InGroup(int slot) => discard ? slot <= 36 : slot is >= 38 and <= 41 or 45;
            if (!InGroup(best)) return Keep(GoalDecisionReason.ProtectedAction);
            double budget = discard ? context.DiscardBudgetQ : context.ResponseBudgetQ;
            if (budget == 0) return Keep(GoalDecisionReason.ZeroBudget);
            int count = 0;
            for (int i = 0; i < primary.Mask.Count; i++)
                if (primary.Mask[i] && InGroup(i)) count++;
            if (count < 2) return Keep(GoalDecisionReason.Forced);
            var target = context.Target.Value;
            var current = Distance(GoalAnalyzer.Analyze(frame, token), target);
            bool specialized = context.Policy == GoalPolicy.ByTarget;
            // A public target tile may be the last claimable copy.
            if (!current.IsFeasible && (!specialized || discard))
                return Keep(GoalDecisionReason.Infeasible);

            var map = Local1300V4Encoder.MapCandidates(o, EncoderStage.Normal);
            var analysis = HandAnalyzer.Analyze(frame, token);
            var inventory = specialized ? new SeatTileCounts(frame) : null;
            var choices = new Estimate?[primary.Mask.Count];
            for (int slot = 0; slot < choices.Length; slot++)
            {
                if (!primary.Mask[slot] || !InGroup(slot)) continue;
                token.ThrowIfCancellationRequested();
                int index = map.PreferredCandidate(slot);
                if (discard)
                {
                    foreach (var cut in analysis.DiscardCandidates)
                    {
                        if (cut.CandidateIndex != index) continue;
                        var goals = GoalAnalyzer.AnalyzeDiscard(frame, index, token);
                        var goal = Distance(goals, target);
                        int? distance = null;
                        if (inventory != null)
                        {
                            int t = ModelTileMapping.FromTile(cut.Tile);
                            inventory.Closed[t]--;
                            distance = HandAnalyzer.TargetShanten(target, goal, frame.VisibleCounts,
                                inventory.Closed, inventory.Fixed, o.MyMelds.Count, token);
                            inventory.Closed[t]++;
                        }
                        choices[slot] = new Estimate(cut.Shanten, goal, distance);
                        break;
                    }
                }
                else if (slot == 45)
                {
                    int? distance = inventory == null ? null : HandAnalyzer.TargetShanten(target, current,
                        frame.VisibleCounts, inventory.Closed, inventory.Fixed, o.MyMelds.Count, token);
                    choices[slot] = new Estimate(analysis.Shanten, current, distance);
                }
                else choices[slot] = EstimateCall(context, index, target, token);

                // A partial comparison can silently change the winner, even
                // when the missing slot happens to have a low model score.
                if (!choices[slot].HasValue) return Keep(GoalDecisionReason.MissingAnalysis);
            }

            if (specialized)
                return ChooseByTarget(frame, target, baseline, map, choices, budget);
            var reference = choices[best]!.Value;
            double bestQ = primary.Scores[best];
            int winner = best;
            double maxDelta = 0;
            bool improvesGoal = false, preservesShanten = false;
            for (int slot = 0; slot < choices.Length; slot++)
            {
                if (slot == best || !choices[slot].HasValue) continue;
                var option = choices[slot]!.Value;
                if (!option.Goal.IsFeasible || option.Goal.Gap >= reference.Goal.Gap) continue;
                improvesGoal = true;
                if (option.Shanten > reference.Shanten) continue;
                preservesShanten = true;
                double loss = bestQ - primary.Scores[slot];
                if (loss > budget) continue;
                // Every strictly positive integer improvement is capped at one.
                double delta = budget - loss;
                // Ascending traversal retains the lowest slot on an exact tie.
                if (delta > maxDelta || (delta == maxDelta && delta > 0 && primary.Scores[slot] > primary.Scores[winner]))
                {
                    maxDelta = delta;
                    winner = slot;
                }
            }
            if (winner == best)
            {
                if (preservesShanten) return Keep(GoalDecisionReason.BudgetExceeded);
                return Keep(improvesGoal ? GoalDecisionReason.ShantenProtected : GoalDecisionReason.NoImprovement);
            }
            return new GoalDecision(baseline, GoalDecisionReason.Reranked,
                map.PreferredCandidate(winner), bestQ - primary.Scores[winner]);
        }

        private readonly struct Estimate
        {
            internal Estimate(ShantenResult shanten, GoalDistance goal, int? targetShanten)
            {
                Shanten = shanten.Standard;
                Minimum = shanten.Minimum;
                Goal = goal;
                TargetShanten = targetShanten;
            }
            internal int Minimum { get; }
            internal int? TargetShanten { get; }
            internal int Shanten { get; }
            internal GoalDistance Goal { get; }
        }

        private static Estimate? EstimateCall(GoalStrategyContext context, int index, AiShuffleTarget target,
            CancellationToken token)
        {
            var frame = context.Frame;
            var o = frame.Observation;
            var cuts = context.CutsFor(index);
            if (cuts == null || cuts.Count == 0 || o.MyHandTileIds.Count + 3 * o.MyMelds.Count != 13)
                return null;
            var call = o.LegalActions[index];
            var melds = new List<AiVisibleMeld>(o.MyMelds) { new AiVisibleMeld(o.Seat, call.Tiles) };
            var inventory = new SeatTileCounts(frame);
            for (int i = 0; i < call.Tiles.Count; i++)
            {
                int t = ModelTileMapping.FromTile(call.Tiles[i]);
                if (i != 0) inventory.Closed[t]--;
                inventory.Fixed[t]++;
            }

            // This hypothetical cut is never returned as a second command.
            Estimate? best = null;
            foreach (var tile in cuts)
            {
                token.ThrowIfCancellationRequested();
                int t = ModelTileMapping.FromTile(tile);
                inventory.Closed[t]--;
                var shanten = HandAnalyzer.AfterCallDiscard(inventory.Closed, melds.Count, inventory.Fixed, token);
                var goals = GoalAnalyzer.AnalyzeShape(frame.VisibleCounts, inventory.Closed, inventory.Fixed, melds);
                var goal = Distance(goals, target);
                int? distance = context.Policy == GoalPolicy.ByTarget
                    ? HandAnalyzer.TargetShanten(target, goal, frame.VisibleCounts, inventory.Closed,
                        inventory.Fixed, melds.Count, token)
                    : null;
                inventory.Closed[t]++;
                var next = new Estimate(shanten, goal, distance);
                if (!best.HasValue || next.Shanten < best.Value.Shanten ||
                    (next.Shanten == best.Value.Shanten && BetterCut(next, best.Value)))
                    best = next;
            }
            return best;
        }

        private static bool BetterCut(Estimate a, Estimate b)
        {
            if (a.TargetShanten != b.TargetShanten)
                return (a.TargetShanten ?? int.MaxValue) < (b.TargetShanten ?? int.MaxValue);
            return BetterGoal(a.Goal, b.Goal);
        }

        private static bool BetterGoal(GoalDistance a, GoalDistance b) =>
            a.IsFeasible != b.IsFeasible ? a.IsFeasible : a.Gap < b.Gap;

        internal static GoalDistance Distance(GoalAnalysis goals, AiShuffleTarget target) => target switch
        {
            AiShuffleTarget.ChinitsuMan => goals.ManFlush,
            AiShuffleTarget.ChinitsuPin => goals.PinFlush,
            AiShuffleTarget.ChinitsuSou => goals.SouFlush,
            AiShuffleTarget.Daisangen => goals.BigThreeDragons,
            AiShuffleTarget.Daisuushii => goals.BigFourWinds,
            AiShuffleTarget.Kokushi => goals.ThirteenOrphans,
            _ => throw new ArgumentOutOfRangeException(nameof(target))
        };
    }
}
