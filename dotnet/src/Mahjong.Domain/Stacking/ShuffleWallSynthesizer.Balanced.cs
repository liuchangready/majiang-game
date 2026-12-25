using System;
using System.Collections.Generic;

namespace Mahjong.Domain.Stacking
{
    public static partial class ShuffleWallSynthesizer
    {
        private sealed class Participant
        {
            public Participant(SeatShufflePlan plan, int dealer, ShuffleBalance balance, int plannedDraws)
            {
                Target = plan.Selection.Target!.Value;
                Goal = balance.Goal(Target);
                Hand = CopySlots(ShuffleSlots.Initial(dealer, plan.Seat));
                Draws = CopySlots(ShuffleSlots.Draws(dealer, plan.Seat, plannedDraws));
                Wanted = ShuffleTargets.Demand(Target);
            }

            public readonly ShuffleTarget Target;
            public readonly ShuffleGoal Goal;
            public readonly int[] Hand, Draws;
            public readonly double[] Wanted;
            public int Limit, Remaining, Cursor;
            public double DrawScale;

            public int Progress(TileId[] wall)
            {
                int[] counts = new int[TileId.TypeCount];
                int count = 0;
                foreach (int slot in Hand)
                {
                    int type = wall[slot].TypeIndex;
                    if (Wanted[type] == 0) continue;
                    if (Target == ShuffleTarget.Kokushi && counts[type]++ > 0) continue;
                    count++;
                }

                return count;
            }
        }

        private static int RoundBudget(double amount, IRandomDecisionSource reader)
        {
            int whole = (int)amount;
            return amount > whole && reader.NextDouble() < amount - whole ? whole + 1 : whole;
        }

        private static void ShapeBalanced(TileId[] wall, int dealer, List<SeatShufflePlan> active,
            ShuffleBalance balance, int plannedDraws, IRandomDecisionSource reader)
        {
            int n = active.Count;
            plannedDraws = ShuffleBalance.DrawHorizon(n, plannedDraws);
            var seats = new Participant[n];
            var order = new int[n];
            var reserved = new HashSet<int>();
            for (int i = 0; i < n; i++)
            {
                var p = new Participant(active[i], dealer, balance, plannedDraws);
                seats[i] = p;
                order[i] = i;
                // 两阶段均禁止从其他参与者的起手与预计摸牌位置取牌。
                reserved.UnionWith(p.Hand);
                reserved.UnionWith(p.Draws);
                double conflict = 0;
                for (int j = 0; j < n; j++)
                    if (j != i) conflict += ShuffleBalance.Conflict(p.Target, active[j].Selection.Target!.Value);
                double level = reader.NextDouble();
                p.Limit = p.Goal.TargetCount + (level < .6 ? -1 : level < .9 ? 0 : 1);
                p.Remaining = RoundBudget(p.Goal.Opening * balance.Scale(n, conflict, true), reader);
                p.DrawScale = balance.Scale(n, conflict, false);
            }

            ShuffledInPlace(order, reader);
            // 优先补足完成度较低的手牌，相同完成度按随机首位轮换。每轮每家最多成功一次。
            bool more;
            int first = 0;
            do
            {
                more = false;
                var waiting = new List<int>();
                for (int i = 0; i < n; i++)
                {
                    int index = order[(i + first) % n];
                    var p = seats[index];
                    if (p.Remaining > 0 && p.Progress(wall) < p.Limit) waiting.Add(index);
                }
                while (waiting.Count > 0)
                {
                    int best = 0;
                    for (int j = 1; j < waiting.Count; j++)
                    {
                        var a = seats[waiting[j]];
                        var b = seats[waiting[best]];
                        if (a.Progress(wall) * b.Limit < b.Progress(wall) * a.Limit) best = j;
                    }
                    var p = seats[waiting[best]];
                    waiting.RemoveAt(best);
                    if (!ImproveOpening(wall, p, reserved, reader)) continue;
                    p.Remaining--;
                    more = true;
                }
                first = (first + 1) % n;
            } while (more);

            if (plannedDraws == 0) return;
            for (int slot = 0; slot < ShuffleSlots.InitialDealTiles; slot++) reserved.Add(slot);
            foreach (var p in seats)
            {
                int advantage = Math.Max(0, p.Progress(wall) - p.Goal.TargetCount + 1);
                int budget = Math.Max(0, p.Goal.Draws - Math.Min(2, advantage));
                p.Remaining = RoundBudget(budget * p.DrawScale, reader);
            }

            ShuffledInPlace(order, reader);
            first = 0;
            do
            {
                more = false;
                for (int i = 0; i < n; i++)
                {
                    var p = seats[order[(i + first) % n]];
                    if (p.Remaining == 0 || p.Cursor == p.Draws.Length) continue;
                    int slot = p.Draws[p.Cursor++];
                    more = true;
                    if (reader.NextDouble() >= p.Goal.Chance) continue;
                    var hand = DrawVirtualHand(wall, slot, p.Hand, p.Draws, p.Target);
                    if (Exchange(wall, p, slot, hand, reserved, reader, false)) p.Remaining--;
                }
                first = (first + 1) % n;
            } while (more);
        }

        private static bool ImproveOpening(TileId[] wall, Participant p,
            HashSet<int> reserved, IRandomDecisionSource reader)
        {
            var hand = new List<TileId>();
            foreach (int slot in p.Hand) hand.Add(wall[slot]);
            var choices = new List<int>();
            foreach (int slot in p.Hand)
            {
                int t = wall[slot].TypeIndex;
                if (p.Wanted[t] == 0 || (p.Target == ShuffleTarget.Kokushi && CountType(hand, t) > 1))
                    choices.Add(slot);
            }
            if (choices.Count == 0) return false;
            if (p.Goal.Preserve > 0 && reader.NextDouble() < p.Goal.Preserve)
            {
                int best = int.MaxValue;
                var loose = new List<int>();
                foreach (int slot in choices)
                {
                    int cost = KeepValue(wall[slot], hand);
                    if (cost < best)
                    {
                        best = cost;
                        loose.Clear();
                    }
                    if (cost == best) loose.Add(slot);
                }
                choices = loose;
            }
            int dest = choices[reader.NextInt(choices.Count)];
            hand.Remove(wall[dest]);
            return Exchange(wall, p, dest, hand, reserved, reader, true);
        }

        private static int KeepValue(TileId tile, List<TileId> hand)
        {
            int t = tile.TypeIndex;
            int count = CountType(hand, t);
            int cost = count >= 3 ? 12 : count == 2 ? 6 : 0;
            if (tile.IsRedFive) cost += 4;
            if (tile.IsNumberTile)
            {
                for (int offset = -2; offset <= 2; offset++)
                {
                    if (offset == 0 || tile.Rank + offset < 1 || tile.Rank + offset > 9) continue;
                    if (CountType(hand, t + offset) > 0) cost += Math.Abs(offset) == 1 ? 3 : 1;
                }
            }
            return cost;
        }

        private static bool Exchange(TileId[] wall, Participant p, int slot, List<TileId> hand,
            HashSet<int> reserved, IRandomDecisionSource reader, bool opening)
        {
            double before = EvaluateTile(wall[slot], p.Target, hand);
            var donors = new List<int>();
            var cumulative = new List<double>();
            double sum = 0;
            for (int d = 0; d < ShuffleSlots.MainWallTiles; d++)
            {
                int type = wall[d].TypeIndex;
                if (reserved.Contains(d) || p.Wanted[type] == 0) continue;
                if (opening && p.Target == ShuffleTarget.Kokushi && CountType(hand, type) > 0) continue;
                double gain = EvaluateTile(wall[d], p.Target, hand) - before;
                if (gain <= 0) continue;
                sum += gain * gain;
                donors.Add(d);
                cumulative.Add(sum);
            }
            if (donors.Count == 0) return false;
            double pick = reader.NextDouble() * sum;
            int i = 0;
            while (i + 1 < donors.Count && pick >= cumulative[i]) i++;
            int donor = donors[i];
            (wall[slot], wall[donor]) = (wall[donor], wall[slot]);
            return true;
        }
    }
}
