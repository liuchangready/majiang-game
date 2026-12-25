using System;
using System.Collections.Generic;
using System.Linq;
using Mahjong.Domain.Stacking;
using Xunit;
using T = Mahjong.Domain.Stacking.ShuffleTarget;

namespace Mahjong.Domain.Tests
{
    public sealed class BalancedShuffleTests
    {
        private static SeatShufflePlan Plan(int seat, T target) =>
            new SeatShufflePlan(seat, new ShuffleSelection(target));

        private static TileId[] Wall(int seed)
        {
            var rng = new Random(seed);
            return Enumerable.Range(0, 136).OrderBy(_ => rng.Next()).Select(i => new TileId(i)).ToArray();
        }

        private static ShuffleSynthesisResult Run(TileId[] wall, int dealer, SeatShufflePlan[] plans,
            ShuffleConfig config, int seed)
        {
            var rng = new Random(seed);
            var pool = Enumerable.Range(0, 512).Select(_ => rng.NextDouble()).ToArray();
            var probe = ShuffleWallSynthesizer.Shape("test", wall, pool, dealer, plans, config);
            Assert.Equal(ShuffleSynthesisErrorCode.TraceNotFullyConsumed, probe.Error!.Code);
            var replay = ShuffleWallSynthesizer.Shape("test", wall, pool[..probe.ConsumedRandomCount], dealer, plans, config);
            Assert.True(replay.IsSuccess, replay.Error?.ToString());
            return replay;
        }

        [Fact]
        public void LegacyAndNewConfigurationsAreExplicitAndIndependent()
        {
            Assert.Null(new ShuffleConfig(enabled: true).Balance);
            Assert.NotNull(ShuffleConfig.ForBalancedRound().Balance);
            Assert.Throws<ArgumentOutOfRangeException>(() => new ShuffleGoal(5, 1, 3, double.NaN));
            Assert.Throws<ArgumentOutOfRangeException>(() => new ShuffleGoal(5, -1, 3, .2));
            Assert.Throws<ArgumentOutOfRangeException>(() => new ShuffleGoal(5, 1, 19, .2));
            Assert.Throws<ArgumentOutOfRangeException>(() => ShuffleBalance.Conflict((T)6, T.Kokushi));
        }

        [Fact]
        public void ConflictIsSymmetricAndOnlyReducesBudgets()
        {
            var g = new ShuffleGoal(5, 2, 1, .4);
            var profile = new ShuffleBalance(g, g, g, g);
            foreach (var x in Enum.GetValues<T>())
            foreach (var y in Enum.GetValues<T>())
            {
                Assert.Equal(ShuffleBalance.Conflict(x, y), ShuffleBalance.Conflict(y, x));
                if (x == y) Assert.Equal(1, ShuffleBalance.Conflict(x, y));
            }
            Assert.Equal(0, ShuffleBalance.Conflict(T.ChinitsuPin, T.ChinitsuSou));
            Assert.Equal(0, ShuffleBalance.Conflict(T.Daisangen, T.Daisuushii));
            Assert.Equal(.2, ShuffleBalance.Conflict(T.ChinitsuMan, T.Kokushi));
            Assert.Equal(.3, ShuffleBalance.Conflict(T.Kokushi, T.Daisangen));
            Assert.Equal(.4, ShuffleBalance.Conflict(T.Kokushi, T.Daisuushii));
            Assert.Equal(.9 / 1.15, profile.Scale(2, 1, true), 10);
            Assert.Equal(.7 / 1.4, profile.Scale(2, 1, false), 10);
            Assert.Equal(.75 / 1.30, profile.Scale(3, 2, true), 10);
            Assert.Equal(.4 / 1.8, profile.Scale(3, 2, false), 10);
            Assert.Equal(0, profile.Scale(4, 0, true));
        }

        [Fact]
        public void FourEffectivePlansAndNoPlansAreIdentitiesEvenWithNewPolicy()
        {
            var config = ShuffleConfig.ForBalancedRound();
            var wall = Wall(25);
            foreach (var plans in new[] { Array.Empty<SeatShufflePlan>(), Enumerable.Range(0, 4).Select(i => Plan(i, (T)i)).ToArray() })
            {
                var result = ShuffleWallSynthesizer.Shape("test", wall, Array.Empty<double>(), 1, plans, config);
                Assert.True(result.IsSuccess);
                Assert.Equal(wall, result.Wall!.WallOrder.ToArray());
                Assert.Empty(result.RandomRequests);
                Assert.Equal(ShuffleSynthesisErrorCode.TraceNotFullyConsumed,
                    ShuffleWallSynthesizer.Shape("test", wall, new[] { .25 }, 1, plans, config).Error!.Code);
            }
            var duplicate = new[] { Plan(2, T.Daisangen), Plan(2, T.Kokushi) };
            Assert.Equal(ShuffleSynthesisErrorCode.DuplicatePlanSeat,
                ShuffleWallSynthesizer.Shape("test", wall, Array.Empty<double>(), 1, duplicate, config).Error!.Code);
        }

        [Fact]
        public void SeeThroughIsResolvedBeforeScalingAndCostsStayOnOriginalPlans()
        {
            var plans = new[] { new ShuffleSelection(T.Daisangen, true), new ShuffleSelection(T.Kokushi),
                new ShuffleSelection(T.ChinitsuMan), new ShuffleSelection(T.Daisuushii) };
            var resolution = ShuffleSeeThroughResolver.Resolve(plans, true);
            Assert.Equal(1, resolution.EffectiveCasterCount);
            Assert.Equal(130, resolution.OriginalPlans.Sum(x => x.Selection.Cost()));
            var config = ShuffleConfig.ForBalancedRound(seeThroughEnabled: true);
            var wall = Wall(99);
            var one = Run(wall, 1, new[] { Plan(0, T.Daisangen) }, config, 1);
            var actual = Run(wall, 1, resolution.EffectivePlans.ToArray(), config, 1);
            Assert.Equal(1, actual.ActivePlanCount);
            Assert.Equal(one.Wall!.WallOrder.ToArray(), actual.Wall!.WallOrder.ToArray());
        }

        [Fact]
        public void AllGoalsPreserveEntitiesAndTypedReplayIsInputOrderIndependent()
        {
            foreach (var target in Enum.GetValues<T>())
            for (int n = 1; n <= 3; n++)
            for (int dealer = 0; dealer < 4; dealer++)
            {
                int seed = 100 * (int)target + 10 * n + dealer;
                var wall = Wall(seed);
                var copy = wall.ToArray();
                var plans = Enumerable.Range(0, n).Select(i => Plan((dealer + i) % 4,
                    dealer % 2 == 0 ? target : (T)(((int)target + i) % 6))).ToArray();
                var config = ShuffleConfig.ForBalancedRound();
                var result = Run(wall, dealer, plans, config, seed + 51);
                var after = result.Wall!.WallOrder;
                Assert.Equal(copy, wall);
                Assert.Equal(136, after.Distinct().Count());
                Assert.Equal(wall.Skip(122), after.Skip(122));
                var events = result.RandomRequests.Select(v => v.Kind == ShuffleTypedRandomDrawKind.NextInt
                    ? ShuffleTypedRandomEvent.ForNextInt(v.Bound, v.Result)
                    : ShuffleTypedRandomEvent.ForNextDouble(v.Value)).ToArray();
                var trace = ShuffleTypedRandomTrace.Create("test", wall, events);
                var typed = ShuffleWallSynthesizer.ShapeWithTypedRandomTrace(trace, dealer, plans.Reverse().ToArray(), config);
                Assert.True(typed.IsSuccess, typed.Error?.ToString());
                Assert.Equal(after.ToArray(), typed.Wall!.WallOrder.ToArray());
                var shortTrace = ShuffleTypedRandomTrace.Create("test", wall, events[..^1]);
                Assert.False(ShuffleWallSynthesizer.ShapeWithTypedRandomTrace(shortTrace, dealer, plans, config).IsSuccess);
                foreach (var p in plans)
                {
                    var t = p.Selection.Target!.Value;
                    var demand = ShuffleTargets.Demand(t);
                    var slots = ShuffleSlots.Initial(dealer, p.Seat);
                    int Count(IReadOnlyList<TileId> order)
                    {
                        var indices = slots.Select(i => order[i].TypeIndex).Where(i => demand[i] > 0);
                        return t == T.Kokushi ? indices.Distinct().Count() : indices.Count();
                    }
                    Assert.True(Count(after) >= Count(wall));
                    var goal = config.Balance!.Goal(t);
                    Assert.True(slots.Count(i => wall[i] != after[i]) <= goal.Opening);
                    Assert.True(ShuffleSlots.Draws(dealer, p.Seat, ShuffleBalance.DrawHorizon(n, config.PlannedDraws)).Count(i => wall[i] != after[i]) <= goal.Draws);
                }
            }
        }

        [Fact]
        public void HorizonReservesOnlyThePlannedPrefixAndHonorsShortWindows()
        {
            Assert.Equal(18, ShuffleBalance.DrawHorizon(1, 18));
            Assert.Equal(9, ShuffleBalance.DrawHorizon(2, 18));
            Assert.Equal(6, ShuffleBalance.DrawHorizon(3, 18));
            Assert.Equal(0, ShuffleBalance.DrawHorizon(4, 18));
            Assert.Equal(2, ShuffleBalance.DrawHorizon(2, 2));
            Assert.Throws<ArgumentOutOfRangeException>(() => ShuffleBalance.DrawHorizon(0, 1));
            Assert.Throws<ArgumentOutOfRangeException>(() => ShuffleBalance.DrawHorizon(1, 19));
            Assert.Throws<ArgumentOutOfRangeException>(() => new ShuffleGoal(4, 3, 1, .2, double.NaN));
            Assert.Throws<InvalidOperationException>(() => ShuffleConfig.ForBalancedRound()
                .WithTier(2, new ShuffleTier(.5, 3, 2)));
        }

        [Theory]
        [InlineData(7, 3)]
        [InlineData(8, 2)]
        [InlineData(9, 1)]
        [InlineData(11, 1)]
        public void StrongStartsLoseUpToTwoSuccessfulDrawExchanges(int manCount, int expected)
        {
            var g = new ShuffleGoal(8, 0, 3, 1);
            var config = ShuffleConfig.ForBalancedRound(new ShuffleBalance(g, g, g, g));
            var wall = Wall(72);
            var initial = ShuffleSlots.Initial(0, 0);
            var future = ShuffleSlots.Draws(0, 0, 18);
            var all = initial.Concat(future).ToArray();
            var ordered = wall.OrderByDescending(t => t.TypeIndex < 9).ToArray();
            var fill = ordered.Take(manCount).Concat(ordered.Where(t => t.TypeIndex >= 9)).ToArray();
            for (int i = 0; i < all.Length; i++)
            {
                int j = Array.IndexOf(wall, fill[i]);
                (wall[all[i]], wall[j]) = (wall[j], wall[all[i]]);
            }
            var shaped = Run(wall, 0, new[] { Plan(0, T.ChinitsuMan) }, config, 15).Wall!.WallOrder;
            Assert.All(initial, i => Assert.Equal(wall[i], shaped[i]));
            Assert.Equal(expected, future.Count(i => wall[i] != shaped[i]));
            Assert.All(future.Take(expected), i => Assert.True(shaped[i].TypeIndex < 9));
        }

        [Fact]
        public void FractionalCapsRoundPerSeatWithoutReducingTheAttemptRate()
        {
            var g = new ShuffleGoal(12, 1, 0, 0);
            var config = ShuffleConfig.ForBalancedRound(new ShuffleBalance(g, g, g, g,
                twoOpening: .5, threeOpening: .5), plannedDraws: 0);
            var plans = new[] { Plan(0, T.ChinitsuMan), Plan(1, T.ChinitsuSou) };
            var wall = Wall(2);
            var pool = new Random(75);
            var hits = new int[2];
            for (int i = 0; i < 400; i++)
            {
                var result = Run(wall, 0, plans, config, pool.Next());
                for (int j = 0; j < 2; j++)
                {
                    int changes = ShuffleSlots.Initial(0, j).Count(x => wall[x] != result.Wall!.WallOrder[x]);
                    Assert.InRange(changes, 0, 1);
                    hits[j] += changes;
                }
            }
            Assert.All(hits, n => Assert.InRange(n, 160, 240));
        }

        [Fact]
        public void ContestedOpeningsRotatePriorityAndNeverUseReservedDraws()
        {
            var g = new ShuffleGoal(6, 5, 0, 0);
            var config = ShuffleConfig.ForBalancedRound(new ShuffleBalance(g, g, g, g));
            var seats = new[] { 0, 1, 2 };
            var plans = seats.Select(s => Plan(s, T.Daisangen)).ToArray();
            var wall = Wall(34);
            var reserved = seats.SelectMany(s => ShuffleSlots.Draws(0, s, 6)).ToArray();
            // Give every seat zero dragons. Only one dragon is available outside protected slots.
            var protectedSlots = seats.SelectMany(s => ShuffleSlots.Initial(0, s)).Concat(reserved).ToHashSet();
            var slots = reserved.Take(11).Append(Enumerable.Range(0, 122).First(i => !protectedSlots.Contains(i))).ToArray();
            var dragons = wall.Where(t => t.TypeIndex >= 31).ToArray();
            for (int i = 0; i < dragons.Length; i++)
            {
                int j = Array.IndexOf(wall, dragons[i]);
                (wall[slots[i]], wall[j]) = (wall[j], wall[slots[i]]);
            }
            var received = new int[3];
            for (int seed = 0; seed < 128; seed++)
            {
                var order = Run(wall, 0, plans, config, seed).Wall!.WallOrder;
                Assert.All(reserved, i => Assert.Equal(wall[i], order[i]));
                int winner = Assert.Single(seats, s => ShuffleSlots.Initial(0, s).Any(i => order[i].TypeIndex >= 31));
                received[winner]++;
            }
            Assert.All(received, n => Assert.InRange(n, 20, 65));
        }

        [Theory]
        [InlineData(0.0, 7)]
        [InlineData(0.5999, 7)]
        [InlineData(0.60, 8)]
        [InlineData(0.8999, 8)]
        [InlineData(0.90, 9)]
        public void LevelSetsAnAbsoluteStartAndDrawChanceDoesNotGateIt(double level, int expected)
        {
            var g = new ShuffleGoal(8, 10, 3, 0);
            var config = ShuffleConfig.ForBalancedRound(new ShuffleBalance(g, g, g, g));
            var plans = new[] { Plan(0, T.ChinitsuMan) };
            var wall = Wall(96);
            var initial = ShuffleSlots.Initial(0, 0);
            int before = initial.Count(i => wall[i].TypeIndex < 9);
            Assert.InRange(before, 1, 6);
            var pool = new double[512];
            pool[0] = level;
            var probe = ShuffleWallSynthesizer.Shape("level", wall, pool, 0, plans, config);
            Assert.Equal(ShuffleSynthesisErrorCode.TraceNotFullyConsumed, probe.Error!.Code);
            var output = ShuffleWallSynthesizer.Shape("level", wall, pool[..probe.ConsumedRandomCount], 0, plans, config);
            var after = output.Wall!.WallOrder;
            Assert.Equal(expected, initial.Count(i => after[i].TypeIndex < 9));
            Assert.Equal(expected - before, initial.Count(i => wall[i] != after[i]));
            Assert.All(ShuffleSlots.Draws(0, 0, 18), i => Assert.Equal(wall[i], after[i]));
        }

        [Fact]
        public void AllFourFamiliesReachTheActualDealtHandsAndUseDistinctOrphans()
        {
            foreach (T target in Enum.GetValues<T>())
            for (int dealer = 0; dealer < 4; dealer++)
            {
                var hand = ShuffleSlots.Initial(dealer, 1);
                var wall = Wall(321 + dealer);
                var config = ShuffleConfig.ForBalancedRound();
                var result = Run(wall, dealer, new[] { Plan(1, target) }, config, 89);
                var dealt = TilePositionMap.CreateDealt(result.Wall!, dealer);
                var actual = dealt.TilesInZone(TileZone.Hand, 1);
                var demand = ShuffleTargets.Demand(target);
                Assert.Equal(hand.Select(i => result.Wall!.WallOrder[i]).OrderBy(t => t.Value),
                    actual.OrderBy(t => t.Value));
                int Count(IEnumerable<TileId> tiles)
                {
                    var indices = tiles.Select(t => t.TypeIndex).Where(t => demand[t] > 0);
                    return target == T.Kokushi ? indices.Distinct().Count() : indices.Count();
                }
                int swaps = hand.Count(i => wall[i] != result.Wall!.WallOrder[i]);
                Assert.Equal(Count(hand.Select(i => wall[i])) + swaps, Count(actual));
            }
        }
    }
}
