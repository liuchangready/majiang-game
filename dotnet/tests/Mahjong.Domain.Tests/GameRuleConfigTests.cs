using System;
using Mahjong.Domain.Cheat;
using Mahjong.Domain.Stacking;
using Xunit;

namespace Mahjong.Domain.Tests
{
    public sealed class GameRuleConfigTests
    {
        [Theory]
        [InlineData(MatchLength.Tonpuusen, 50, 1)]
        [InlineData(MatchLength.Hanchan, 100, 2)]
        public void RevisionOnePreservesThePublishedRoomRules(MatchLength length, int points, int winds)
        {
            GameRuleConfig rules = GameRuleConfig.Restore(1, length);
            Assert.Same(rules, GameRuleConfig.Product(length));
            Assert.Equal(length, rules.Match.Length);
            Assert.Equal(winds, rules.Match.Winds.Count);
            Assert.False(rules.Match.AllowWestExtension);
            Assert.True(rules.AutomaticFourWinds);
            Assert.True(rules.AutomaticFourKans);
            Assert.True(rules.Economy.Enabled);
            Assert.Equal(points, rules.Economy.InitialPoints);
            Assert.Equal(3, rules.Economy.Costs.Count);
            Assert.All(rules.Economy.Costs.Values, cost => Assert.Equal(10, cost));
            Assert.Equal(30, rules.TargetCost);
            Assert.Equal(10, rules.SeeThroughCost);
            Assert.Equal(5000L, rules.SleeveBloom.OffTurnChoiceMillis);
            Assert.Same(ShuffleBalance.Default, rules.Shuffle.Balance);
            Assert.Equal(0.20, GameRuleConfig.ProductAiOpeningProbability);
            Assert.Equal(60, GameRuleConfig.ProductAiMaxSpendPerRound);
            CheatState initial = rules.CreateCheatState();
            Assert.Equal(CheatLifecycleMode.RuntimeArming, initial.LifecycleMode);
            Assert.Equal(rules.TraitsVersion, initial.CharacterTraitsVersion);
            Assert.All(initial.Ledger.Balances, balance => Assert.Equal(points, balance));
        }

        [Fact]
        public void LegacyProfilesAreNotProductRevisions()
        {
            Assert.Equal(120, GameRuleConfig.LegacyLocal.Economy.InitialPoints);
            Assert.Equal(1000, GameRuleConfig.LegacyRemote.Economy.InitialPoints);
            Assert.Equal(CheatLifecycleMode.Legacy, GameRuleConfig.LegacyRemote.LifecycleMode);
            Assert.Throws<ArgumentOutOfRangeException>(() => GameRuleConfig.Restore(0, MatchLength.Hanchan));
            Assert.Throws<ArgumentOutOfRangeException>(() => GameRuleConfig.Restore(2, MatchLength.Hanchan));
            Assert.Throws<ArgumentOutOfRangeException>(() => GameRuleConfig.Product((MatchLength)255));
        }
    }
}
