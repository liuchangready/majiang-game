using System;
using System.Collections.Generic;
using System.Threading;

namespace Mahjong.Ai
{
    // Diagnostic estimate only: missed draws are pooled, so their changing tile
    // composition is not tracked. It must not be treated as model compatibility.
    internal sealed class ForecastCurve
    {
        internal double[] Ready { get; }
        internal double[] Win { get; }
        internal double[] Points { get; }
        internal bool ReadyChoiceSensitive { get; set; }
        internal bool WinChoiceSensitive { get; set; }
        internal ForecastCurve(int turns) { Ready = new double[turns]; Win = new double[turns]; Points = new double[turns]; }
    }

    internal sealed class ForecastResult
    {
        internal bool Covered { get; set; }
        internal bool ChoiceSensitive { get; set; }
        internal IReadOnlyDictionary<int, ForecastCurve> Curves { get; set; } = new Dictionary<int, ForecastCurve>();
    }

    internal static class MultiStepForecast
    {
        internal static ForecastResult Calculate(int[] counts, int[] unseen, ulong legalDiscards,
            ForecastShapes shapes, int turns, CancellationToken token, int maxStates = 262144)
        {
            if (counts == null || unseen == null || counts.Length != 34 || unseen.Length != 34)
                throw new ArgumentException("Expected 34 tile counts.");
            if (shapes == null) throw new ArgumentNullException(nameof(shapes));
            if (turns < 0 || turns > 17 || maxStates < 1) throw new ArgumentOutOfRangeException();
            int n = 0, total = 0;
            for (int i = 0; i < 34; i++)
            {
                if (counts[i] < 0 || unseen[i] < 0 || counts[i] + unseen[i] > 4)
                    throw new ArgumentException("Invalid tile counts.");
                n += counts[i]; total += unseen[i];
            }
            if (n % 3 != 1 && n % 3 != 2) throw new ArgumentException("Expected a 13- or 14-tile equivalent hand.");
            token.ThrowIfCancellationRequested();
            var result = new ForecastResult();
            if (total < turns) return result;
            var hand = (int[])counts.Clone();
            var pool = (int[])unseen.Clone();
            var solver = new Solver(shapes, token, maxStates, total, turns);
            var curves = new Dictionary<int, ForecastCurve>();
            try
            {
                if (n % 3 == 1)
                    curves.Add(-1, solver.Curve(hand, pool));
                else
                {
                    ulong cuts = shapes.PreservingCuts(hand) & legalDiscards;
                    if (shapes.ForcedDiscard >= 0) cuts &= 1UL << shapes.ForcedDiscard;
                    for (int t = 0; t < 34; t++)
                    {
                        if ((cuts & (1UL << t)) == 0 || hand[t] == 0) continue;
                        hand[t]--;
                        curves.Add(t, solver.Curve(hand, pool, t));
                        hand[t]++;
                    }
                }
                token.ThrowIfCancellationRequested();
                result.Covered = curves.Count != 0;
                result.Curves = curves;
                foreach (var curve in curves.Values)
                    result.ChoiceSensitive |= curve.ReadyChoiceSensitive || curve.WinChoiceSensitive;
            }
            catch (LimitException) { }
            return result;
        }

        private sealed class LimitException : Exception { }
        private readonly struct Value
        {
            internal readonly double Ready, Win, Points;
            internal readonly bool ReadyChoice, WinChoice, Valid;
            internal Value(double ready, double win, bool readyChoice = false, bool winChoice = false, double points = 0)
            { Ready = ready; Win = win; Points = points; ReadyChoice = readyChoice; WinChoice = winChoice; Valid = true; }
        }

        // For equal expected points prefer honors, then outer ranks.
        private static readonly int[] TieOrder = {
            27,28,29,30,31,32,33,0,8,9,17,18,26,1,7,10,16,19,25,2,6,11,15,20,24,3,5,12,14,21,23,4,13,22
        };

        internal static int MostOuts(int[] hand, int[] pool, ForecastShapes shapes)
        {
            if (shapes.ForcedDiscard >= 0) return shapes.ForcedDiscard;
            ulong cuts = shapes.PreservingCuts(hand);
            int best = -1, maximum = -1;
            foreach (int cut in TieOrder)
            {
                if ((cuts & (1UL << cut)) == 0) continue;
                hand[cut]--;
                ulong draws = shapes.Improving(hand);
                hand[cut]++;
                int outs = 0;
                for (int t = 0; t < 34; t++)
                    if ((draws & (1UL << t)) != 0) outs += pool[t];
                if (outs > maximum || (outs == maximum && IsRed(best) && !IsRed(cut)))
                {
                    maximum = outs;
                    best = cut;
                }
            }
            return best;

            bool IsRed(int t) => hand[t] == 1 && (shapes.HeldRed & ForecastShapes.RedBit(t)) != 0;
        }

        private sealed class Solver
        {
            private readonly ForecastShapes shapes;
            private readonly CancellationToken token;
            private readonly int limit, total, turns;
            private int used;
            private readonly Dictionary<(ulong, ulong, ulong, ulong), Value[]> memo =
                new Dictionary<(ulong, ulong, ulong, ulong), Value[]>();

            internal Solver(ForecastShapes shapes, CancellationToken token, int limit, int total, int turns)
            { this.shapes = shapes; this.token = token; this.limit = limit; this.total = total; this.turns = turns; }

            internal ForecastCurve Curve(int[] hand, int[] pool, int cut = -1)
            {
                int held = shapes.HeldRed;
                if (cut >= 0 && hand[cut] == 0) held &= ~ForecastShapes.RedBit(cut);
                Value[] values = Solve(hand, pool, held, shapes.UnknownRed);
                var curve = new ForecastCurve(turns);
                for (int i = 0; i < turns; i++)
                {
                    Value v = values[i];
                    if (!v.Valid) throw new LimitException();
                    curve.Ready[i] = v.Ready; curve.Win[i] = v.Win; curve.Points[i] = v.Points;
                    curve.ReadyChoiceSensitive |= v.ReadyChoice;
                    curve.WinChoiceSensitive |= v.WinChoice;
                }
                return curve;
            }

            private Value[] Solve(int[] hand, int[] pool, int heldRed, int unknownRed)
            {
                token.ThrowIfCancellationRequested();
                var hk = ForecastShapes.Key(hand);
                var pk = ForecastShapes.Key(pool);
                // Each packed half holds 17 counts of three bits. High bits hold
                // the red flags so that equal tile counts can still score differently.
                var key = (hk.Item1 | ((ulong)heldRed << 51), hk.Item2,
                    pk.Item1 | ((ulong)unknownRed << 51), pk.Item2);
                if (memo.TryGetValue(key, out Value[] cached)) return cached;
                // Count the time-point cells as well as distinct hands.
                if (turns + 1 > limit - used) throw new LimitException();
                used += turns + 1;
                int distance = shapes.Distance(hand);
                if (distance < 0 || distance > 3) throw new LimitException();
                var values = new Value[turns + 1];
                memo.Add(key, values);
                values[turns] = new Value(distance == 0 ? 1 : 0, 0);
                if (turns == 0) return values;

                ulong improves = shapes.Improving(hand);
                int outs = 0, winners = 0;
                for (int t = 0; t < 34; t++)
                    if ((improves & (1UL << t)) != 0) outs += pool[t];

                // Probability recurrence retains double precision. For EV the order
                // of single-precision additions affects integer cut comparisons.
                Span<float> survival = stackalloc float[turns];
                survival[0] = 1;
                for (int j = 1; j < turns; j++)
                    survival[j] = survival[j - 1] * Math.Max(0, total - outs - j + 1) / (total - j + 1);
                Span<float> expected = stackalloc float[turns];
                expected.Clear();
                Span<float> payouts = stackalloc float[4];
                var branches = new List<(int Weight, Value[] Selected)>();
                for (int t = 0; t < 34; t++)
                {
                    if ((improves & (1UL << t)) == 0 || pool[t] == 0) continue;
                    // A structural hit ends the wait, even when the open hand
                    // has no yaku and contributes no win or payout.
                    int availableRed = unknownRed & ForecastShapes.RedBit(t);
                    int regular = pool[t] - (availableRed != 0 ? 1 : 0);
                    for (int kind = 0; kind <= (availableRed == 0 ? 0 : 1); kind++)
                    {
                        int weight = kind == 0 ? regular : 1;
                        if (weight == 0) continue;
                        int takenRed = kind == 0 ? 0 : availableRed;
                        int nextHeld = heldRed | takenRed;
                        if (distance == 0)
                        {
                            payouts.Clear();
                            if (!shapes.AddPayout(hand, t, nextHeld, pool, payouts)) continue;
                            winners += weight;
                            Accumulate(expected, survival, weight, payouts, null);
                            continue;
                        }
                        hand[t]++;
                        pool[t]--;
                        ulong cuts = shapes.PreservingCuts(hand);
                        var choices = new List<Value[]>();
                        foreach (int cut in TieOrder)
                        {
                            if ((cuts & (1UL << cut)) == 0 || hand[cut] == 0) continue;
                            int mask = ForecastShapes.RedBit(cut);
                            if (hand[cut] == 1 && (nextHeld & mask) != 0) continue;
                            hand[cut]--;
                            choices.Add(Solve(hand, pool, nextHeld, unknownRed & ~takenRed));
                            hand[cut]++;
                        }
                        // A lone red five comes after all ordinary cuts in a tie.
                        for (int cut = 4; cut < 27; cut += 9)
                        {
                            int mask = ForecastShapes.RedBit(cut);
                            if ((cuts & (1UL << cut)) == 0 || hand[cut] != 1 || (nextHeld & mask) == 0) continue;
                            hand[cut]--;
                            choices.Add(Solve(hand, pool, nextHeld & ~mask, unknownRed & ~takenRed));
                            hand[cut]++;
                        }
                        hand[t]--;
                        pool[t]++;
                        if (choices.Count == 0) throw new LimitException();
                        var selected = new Value[turns];
                        for (int j = 0; j < turns; j++) selected[j] = Choose(choices, j + 1);
                        Accumulate(expected, survival, weight, default, selected);
                        branches.Add((weight, selected));
                    }
                }
                for (int i = turns - 1; i >= 0; i--)
                {
                    token.ThrowIfCancellationRequested();
                    // If all remaining tiles improve the hand, there is no
                    // later first hit. Its unreachable tail is a known zero,
                    // not a search failure. A ready hand stays ready.
                    if (survival[i] == 0)
                    {
                        values[i] = new Value(distance == 0 ? 1 : 0, 0);
                        continue;
                    }
                    int remaining = total - i;
                    if (remaining <= 0 || outs > remaining || (remaining > outs && !values[i + 1].Valid)) continue;
                    Value miss = values[i + 1];
                    double ready = miss.Ready * (remaining - outs) / remaining;
                    double win = miss.Win * (remaining - outs) / remaining;
                    bool rc = remaining > outs && miss.ReadyChoice, wc = remaining > outs && miss.WinChoice;
                    if (distance == 0)
                    {
                        ready = 1;
                        win += (double)winners / remaining;
                    }
                    bool valid = true;
                    foreach (var branch in branches)
                    {
                        Value best = branch.Selected[i];
                        if (!best.Valid) { valid = false; break; }
                        rc |= best.ReadyChoice;
                        wc |= best.WinChoice;
                        ready += (double)branch.Weight / remaining * best.Ready;
                        win += (double)branch.Weight / remaining * best.Win;
                    }
                    if (valid) values[i] = new Value(ready, win, rc, wc, expected[i]);
                }
                return values;
            }

            private static Value Choose(List<Value[]> choices, int time)
            {
                Value first = choices[0][time], best = first;
                bool rc = false, wc = false;
                foreach (var choice in choices)
                {
                    Value next = choice[time];
                    if (!next.Valid) return default;
                    rc |= next.ReadyChoice || Math.Abs(first.Ready - next.Ready) > 1e-12;
                    wc |= next.WinChoice || Math.Abs(first.Win - next.Win) > 1e-12;
                    if ((int)next.Points > (int)best.Points) best = next;
                }
                return new Value(best.Ready, best.Win, rc, wc, best.Points);
            }

            private void Accumulate(Span<float> expected, ReadOnlySpan<float> survival, int weight,
                ReadOnlySpan<float> payouts, Value[]? continuation)
            {
                for (int start = 0; start < turns && survival[start] > 0; start++)
                {
                    for (int hit = start; hit < turns && survival[hit] > 0; hit++)
                    {
                        float chance = (float)weight / (total - hit) * survival[hit] / survival[start];
                        if (continuation != null)
                            expected[start] += chance * (float)continuation[hit].Points;
                        else
                        {
                            int bonus = shapes.LastDrawBonus && hit == turns - 1 ? 1 : 0;
                            if (shapes.AssumeRiichi && hit == start) bonus++;
                            if (shapes.DoubleRiichiAvailable && start == 0) bonus++;
                            expected[start] += chance * payouts[bonus];
                        }
                    }
                }
            }
        }
    }
}
