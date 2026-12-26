using System;
using System.IO;
using Mahjong.Domain;
using Mahjong.Domain.Cheat;
using Xunit;

namespace Mahjong.TableRuntime.Tests
{
    public sealed class GameRuleCheckpointTests
    {
        [Theory]
        [InlineData(MatchLength.Tonpuusen)]
        [InlineData(MatchLength.Hanchan)]
        public void CheckpointBindsRulesAndAllFourCharacters(MatchLength length)
        {
            GameRuleConfig rules = GameRuleConfig.Product(length);
            var state = rules.CreateCheatState().WithSeatCharacters(
                new SeatCharacters(new[] { "owl", "octopus", "snail", "skunk" }));
            var bytes = TableCheatLedgerCheckpointCodec.Encode(TableCheatLedgerCheckpoint.FromCheatState(state, rules));
            Assert.Equal(9, BitConverter.ToInt32(bytes, 4));
            var restored = TableCheatLedgerCheckpointCodec.Decode(bytes);
            Assert.Same(rules, restored.GameRules);
            Assert.Equal(state.SeatCharacters, restored.RestoreCheatState().SeatCharacters);
            Assert.Equal(bytes, TableCheatLedgerCheckpointCodec.Encode(restored));
            Assert.Throws<InvalidDataException>(() => TableCheatLedgerCheckpointCodec.Decode(bytes[..^1]));
            bytes[^1] = (byte)(length == MatchLength.Tonpuusen ? MatchLength.Hanchan : MatchLength.Tonpuusen);
            Assert.Throws<InvalidDataException>(() => TableCheatLedgerCheckpointCodec.Decode(bytes));
            bytes[^1] = (byte)length;
            bytes[^5] = 99;
            Assert.Throws<InvalidDataException>(() => TableCheatLedgerCheckpointCodec.Decode(bytes));
        }

        [Fact]
        public void CannotOverrideEconomyOrActivationModeOrUpgradeAnOldCheckpointByGuessing()
        {
            var game = GameRuleConfig.Product(MatchLength.Hanchan);
            var state = game.CreateCheatState();
            var legacyBytes = TableCheatLedgerCheckpointCodec.Encode(TableCheatLedgerCheckpoint.FromCheatState(state));
            Assert.Null(TableCheatLedgerCheckpointCodec.Decode(legacyBytes).GameRules);
            Assert.Throws<InvalidDataException>(() => TableCheatLedgerCheckpoint.FromCheatState(
                state.WithLifecycleMode(CheatLifecycleMode.Legacy), game));
            var options = new TableActorOptions { GameRules = game, CheatEconomy = GameRuleConfig.LegacyRemote.Economy };
            Assert.Throws<ArgumentException>(() => options.Validate());
            options.CheatEconomy = null;
            options.SleeveBloomConfig = new SleeveBloomConfig(true, 6000);
            Assert.Throws<ArgumentException>(() => options.Validate());
            Assert.Throws<ArgumentException>(() => new TableRecoveryOptions("owner", "boot", 1, TimeSpan.FromSeconds(30),
                cheatEconomy: GameRuleConfig.LegacyRemote.Economy, gameRules: game));
        }
    }
}
