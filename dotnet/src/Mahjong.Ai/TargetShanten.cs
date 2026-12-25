using System;
using System.Collections.Generic;
using System.Threading;

namespace Mahjong.Ai
{
    public static partial class HandAnalyzer
    {
        // Input is an equivalent 13-tile state. Visible counts include all
        // held, fixed and discarded copies, even the hypothetical discard.
        // A non-null result is a structural lower bound, never a win claim.
        internal static int? TargetShanten(AiShuffleTarget target, GoalDistance goal,
            IReadOnlyList<int> visible, int[] hand, int[] fixedCounts, int melds, CancellationToken token)
        {
            token.ThrowIfCancellationRequested();
            if (!goal.IsFeasible) return null;
            if (target == AiShuffleTarget.Kokushi) return goal.Gap - 1;

            // The existing suit search allows at most 4 - blocked[t] copies.
            // Here the available supply is hand[t] + (4 - visible[t]).
            var blocked = new int[34];
            for (int i = 0; i < 34; i++) blocked[i] = visible[i] - hand[i];
            int need = 4 - melds;
            if (target is AiShuffleTarget.Daisuushii or AiShuffleTarget.Daisangen)
            {
                int first = target == AiShuffleTarget.Daisuushii ? 27 : 31;
                int end = first == 27 ? 31 : 34;
                for (int t = first; t < end; t++)
                {
                    if (fixedCounts[t] == 0) need--;
                    // A required triplet leaves at most one copy, which
                    // cannot form the pair or any additional honor set.
                    blocked[t] = 4;
                }
                if (need < 0 || need > 1) return null;

                // Winds need a pair only. Dragons may also need one set.
                // When both use the same suit, search them jointly so that
                // the same physical copy cannot satisfy two requirements.
                int pair = Infinity, set = Infinity, both = Infinity;
                for (int suit = 0; suit < 4; suit++)
                {
                    token.ThrowIfCancellationRequested();
                    var dist = SuitDistances(suit, hand, blocked, need, null);
                    int localPair = dist[0, 1].Cost;
                    if (need == 1)
                    {
                        int localSet = dist[1, 0].Cost;
                        both = Math.Min(both, Math.Min(dist[1, 1].Cost, Math.Min(pair + localSet, set + localPair)));
                        set = Math.Min(set, localSet);
                    }
                    pair = Math.Min(pair, localPair);
                }
                int rest = need == 0 ? pair : both;
                return rest == Infinity ? null : goal.Gap + rest - 1;
            }

            int group = target switch
            {
                AiShuffleTarget.ChinitsuMan => 0,
                AiShuffleTarget.ChinitsuPin => 1,
                AiShuffleTarget.ChinitsuSou => 2,
                _ => throw new ArgumentOutOfRangeException(nameof(target))
            };
            int cost = SuitDistances(group, hand, blocked, need, null)[need, 1].Cost;
            if (melds == 0)
            {
                // The project's seven-pairs rule permits two pairs of one type.
                int pairs = 0, oneAway = 0, capacity = 0;
                for (int i = group * 9; i < group * 9 + 9; i++)
                {
                    pairs += hand[i] / 2;
                    capacity += (4 - blocked[i]) / 2;
                    if (hand[i] % 2 != 0 && visible[i] < 4) oneAway++;
                }
                if (capacity >= 7) cost = Math.Min(cost, 2 * (7 - pairs) - Math.Min(oneAway, 7 - pairs));
            }
            return cost == Infinity ? null : cost - 1;
        }
    }
}
