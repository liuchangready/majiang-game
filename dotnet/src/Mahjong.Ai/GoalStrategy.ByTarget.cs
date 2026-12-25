using System;
using Mahjong.Domain;

namespace Mahjong.Ai
{
    public static partial class GoalStrategy
    {
        // Experimental upper limits in the original model's Q units. A caller
        // may always tighten them, including setting either budget to zero.
        private readonly struct Profile
        {
            internal Profile(int maxShanten, int maxGap, double discard, double response)
            {
                MaxShanten = maxShanten;
                MaxGap = maxGap;
                Discard = discard;
                Response = response;
            }
            internal int MaxShanten { get; }
            internal int MaxGap { get; }
            internal double Discard { get; }
            internal double Response { get; }
        }

        private static Profile Settings(AiShuffleTarget target) => target switch
        {
            AiShuffleTarget.ChinitsuMan or AiShuffleTarget.ChinitsuPin or AiShuffleTarget.ChinitsuSou
                => new Profile(3, 5, 0.60, 0.45),
            AiShuffleTarget.Daisangen => new Profile(4, 4, 0.85, 1.00),
            AiShuffleTarget.Daisuushii => new Profile(4, 5, 1.05, 1.25),
            AiShuffleTarget.Kokushi => new Profile(4, 5, 1.50, 1.50),
            _ => throw new ArgumentOutOfRangeException(nameof(target))
        };

        private static bool SupportsCall(AiShuffleTarget target, LegalActionOption action)
        {
            if (action.Kind is not (LegalActionKind.Chi or LegalActionKind.Pon)) return true;
            int type = ModelTileMapping.FromTile(action.Tile!.Value);
            return target switch
            {
                AiShuffleTarget.ChinitsuMan => type < 9,
                AiShuffleTarget.ChinitsuPin => type >= 9 && type < 18,
                AiShuffleTarget.ChinitsuSou => type >= 18 && type < 27,
                AiShuffleTarget.Daisangen => action.Kind == LegalActionKind.Pon && type >= 31,
                AiShuffleTarget.Daisuushii => action.Kind == LegalActionKind.Pon && type >= 27 && type < 31,
                AiShuffleTarget.Kokushi => false,
                _ => false
            };
        }

        private static GoalDecision ChooseByTarget(SeatFrame frame, AiShuffleTarget target,
            BaselineDiagnostic baseline, EncoderActionMap map, Estimate?[] choices, double budget)
        {
            GoalDecision Keep(GoalDecisionReason reason) => new GoalDecision(baseline, reason, baseline.CandidateIndex, 0);
            var model = baseline.Primary!;
            int best = model.BestSlot;
            var reference = choices[best]!.Value;
            var o = frame.Observation;
            var profile = Settings(target);
            double cap = Math.Min(budget, best <= 36 ? profile.Discard : profile.Response);
            bool threatened = false;
            foreach (var e in frame.History.Events)
                if (e.Kind == VisibleEventKind.RiichiAccepted && e.Seat != o.Seat) threatened = true;

            bool possible = false, close = false, timely = false, improves = false, safe = false;
            int winner = best;
            double bestDelta = 0;
            double bestQ = model.Scores[best];
            for (int slot = 0; slot < choices.Length; slot++)
            {
                if (!choices[slot].HasValue) continue;
                var option = choices[slot]!.Value;
                if (!option.TargetShanten.HasValue) continue;
                possible = true;
                int distance = option.TargetShanten.Value;
                if (distance > profile.MaxShanten || option.Goal.Gap > profile.MaxGap) continue;
                close = true;
                // Late or against an accepted riichi, leave defense to the
                // original model unless the target is at most one away.
                if ((distance > 1 && (threatened || o.RemainingWallCount < 28)) ||
                    o.RemainingWallCount < 4 * (distance + 1)) continue;
                timely = true;
                if (slot == best || !SupportsCall(target, o.LegalActions[map.PreferredCandidate(slot)])) continue;

                bool closer = !reference.TargetShanten.HasValue || distance < reference.TargetShanten.Value;
                bool betterSupply = distance == reference.TargetShanten && option.Goal.Gap < reference.Goal.Gap;
                if (!closer && !betterSupply) continue;
                improves = true;
                // Kokushi cannot use sets. Keep the best overall shanten
                // including specials, even if the four-set hand gets worse.
                if (option.Minimum > reference.Minimum ||
                    (target != AiShuffleTarget.Kokushi && option.Shanten > reference.Shanten)) continue;
                safe = true;
                double loss = bestQ - model.Scores[slot];
                double delta = (closer ? cap : 0.5 * cap) - loss;
                // Slots are traversed in ascending order for deterministic ties.
                if (delta > bestDelta || (delta == bestDelta && delta > 0 && model.Scores[slot] > model.Scores[winner]))
                {
                    winner = slot;
                    bestDelta = delta;
                }
            }
            if (winner != best)
                return new GoalDecision(baseline, GoalDecisionReason.Reranked, map.PreferredCandidate(winner),
                    bestQ - model.Scores[winner]);
            if (!possible) return Keep(GoalDecisionReason.Infeasible);
            if (!close) return Keep(GoalDecisionReason.TargetTooFar);
            if (!timely) return Keep(GoalDecisionReason.LateOrThreatened);
            if (!improves) return Keep(GoalDecisionReason.NoImprovement);
            return Keep(safe ? GoalDecisionReason.BudgetExceeded : GoalDecisionReason.ShantenProtected);
        }
    }
}
