using System;
using System.Linq;
using Mahjong.Domain;
using Mahjong.Domain.Stacking;
using Xunit;
using T = Mahjong.Domain.Stacking.ShuffleTarget;

namespace Mahjong.LocalHost.Tests
{
    public sealed class BalancedOpeningTests
    {
        [Theory]
        [InlineData(0)]
        [InlineData(1)]
        [InlineData(2)]
        [InlineData(3)]
        public void NewDealsUseTheCalibratedWallAndChargeOnlyOriginalSelections(int dealer)
        {
            foreach (T target in Enum.GetValues<T>())
            {
                CheckDeal(dealer, new ShuffleSelection?[] { new ShuffleSelection(target), null, null, null });
                CheckDeal(dealer, new ShuffleSelection?[]
                {
                    null, new ShuffleSelection(target), null, new ShuffleSelection(target)
                });
                CheckDeal(dealer, new ShuffleSelection?[]
                {
                    new ShuffleSelection(target), null, new ShuffleSelection(T.Kokushi), new ShuffleSelection(T.Daisangen)
                });
                CheckDeal(dealer, new ShuffleSelection?[]
                {
                    new ShuffleSelection(T.Daisuushii), new ShuffleSelection(target, true), null, new ShuffleSelection(T.Kokushi)
                });
            }
        }

        [Fact]
        public void NoEffectivePlanAndFourEffectivePlansConsumeOnlyTheBaseShuffle()
        {
            CheckDeal(0, new ShuffleSelection?[4]);
            CheckDeal(2, new ShuffleSelection?[]
            {
                new ShuffleSelection(T.Kokushi, true), new ShuffleSelection(T.Daisangen, true), null, null
            });
            CheckDeal(1, new ShuffleSelection?[]
            {
                new ShuffleSelection(T.Kokushi), new ShuffleSelection(T.Daisangen),
                new ShuffleSelection(T.Daisuushii), new ShuffleSelection(T.ChinitsuPin)
            });
        }

        private static void CheckDeal(int dealer, ShuffleSelection?[] choices)
        {
            // Reproduce the initial Fisher-Yates shuffle independently of the host.
            var reference = new DeterministicEnvironment().Create();
            var order = Enumerable.Range(0, TileId.Count).Select(i => new TileId(i)).ToArray();
            for (int i = order.Length - 1; i > 0; i--)
            {
                int j = reference.ResolveInt(i + 1);
                (order[i], order[j]) = (order[j], order[i]);
            }
            var frozen = ShuffleSeeThroughResolver.Resolve(choices, true);
            var expected = ShuffleWallSynthesizer.ShapeAndRecord("expected", order, reference.ResolveDouble,
                dealer, frozen.EffectivePlans, ShuffleConfig.ForBalancedRound(seeThroughEnabled: true));
            Assert.True(expected.IsSuccess, expected.Error?.ToString());
            if (frozen.EffectiveCasterCount is 0 or 4)
            {
                Assert.Empty(expected.RandomRequests);
                Assert.Equal(order, expected.Wall!.WallOrder.ToArray());
            }

            var environment = new DeterministicEnvironment().Create();
            var options = new LocalTableHostOptions
            {
                RoomId = "balanced-local",
                Environment = environment,
                OpeningSelections = choices
            };
            var facts = new LocalSnapshotFacts(environment, environment.ResolveClock(), options);
            var actual = facts.CreateRound(options, "balanced-local-r2", dealer, 1, dealer, 0,
                new long[] { 25000, 25000, 25000, 25000 }, 0);
            var dealt = TilePositionMap.CreateDealt(expected.Wall!, dealer);
            Assert.True(TilePositionMap.Validate(actual.Tiles).IsValid);
            foreach (TileId tile in order) Assert.Equal(dealt.PositionOf(tile), actual.Tiles.PositionOf(tile));
            Assert.Equal(reference.ResolveDouble(), environment.ResolveDouble());
            Assert.Equal(choices.Select(choice => 120 - (choice?.Cost() ?? 0)),
                LocalSnapshotFacts.CreateInitialCheatState(options).Ledger.Balances);
        }
    }
}
