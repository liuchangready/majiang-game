using System;
using System.IO;
using Mahjong.Domain;
using Mahjong.Domain.Cheat;
using Mahjong.TableRuntime;
using Mahjong.TableService;
using Xunit;

namespace Mahjong.TableService.Tests
{
    [CollectionDefinition("Process environment", DisableParallelization = true)]
    public sealed class ProcessEnvironmentCollection { }

    [Collection("Process environment")]
    public sealed class RoomRulesConfigurationTests
    {
        [Theory]
        [InlineData(null, MatchLength.Hanchan)]
        [InlineData("", MatchLength.Hanchan)]
        [InlineData(" Hanchan ", MatchLength.Hanchan)]
        [InlineData("tonpuusen", MatchLength.Tonpuusen)]
        public void ProgramLoadsTrustedMatchLengthFromEnvironment(string? value, MatchLength expected)
        {
            string? previous = Environment.GetEnvironmentVariable("TABLESERVICE_MATCH_LENGTH");
            try
            {
                Environment.SetEnvironmentVariable("TABLESERVICE_MATCH_LENGTH", value);
                Assert.Equal(expected, Program.LoadOptions().GameRules.Length);
            }
            finally
            {
                Environment.SetEnvironmentVariable("TABLESERVICE_MATCH_LENGTH", previous);
            }
        }

        [Theory]
        [InlineData("short")]
        [InlineData("1")]
        public void ProgramRejectsUnknownMatchLength(string value)
        {
            string? previous = Environment.GetEnvironmentVariable("TABLESERVICE_MATCH_LENGTH");
            try
            {
                Environment.SetEnvironmentVariable("TABLESERVICE_MATCH_LENGTH", value);
                Assert.Throws<ArgumentException>(() => Program.LoadOptions());
            }
            finally
            {
                Environment.SetEnvironmentVariable("TABLESERVICE_MATCH_LENGTH", previous);
            }
        }

        private static byte[] Save(CheatState state, GameRuleConfig? rules = null) =>
            TableCheatLedgerCheckpointCodec.Encode(TableCheatLedgerCheckpoint.FromCheatState(state, rules));

        [Theory]
        [InlineData(MatchLength.Tonpuusen)]
        [InlineData(MatchLength.Hanchan)]
        public void RecoveryUsesVersionedRulesFromCheckpoint(MatchLength length)
        {
            GameRuleConfig rules = GameRuleConfig.Product(length);
            GameRuleConfig restored = PostgresTableHostRegistry.ResolveRecoveryRules(Save(rules.CreateCheatState(), rules));
            Assert.Same(rules, restored);
        }

        [Fact]
        public void RecoveryRecognizesOnlyTheUnversionedLegacyRemoteShape()
        {
            GameRuleConfig legacy = GameRuleConfig.LegacyRemote;
            Assert.Same(legacy, PostgresTableHostRegistry.ResolveRecoveryRules(Save(legacy.CreateCheatState())));
            Assert.Throws<InvalidOperationException>(() => PostgresTableHostRegistry.ResolveRecoveryRules(
                Save(GameRuleConfig.LegacyLocal.CreateCheatState())));
            Assert.Throws<InvalidOperationException>(() => PostgresTableHostRegistry.ResolveRecoveryRules(
                Save(legacy.CreateCheatState().WithLifecycleMode(CheatLifecycleMode.RuntimeArming))));
            Assert.Throws<InvalidOperationException>(() => PostgresTableHostRegistry.ResolveRecoveryRules(null));
        }

        [Fact]
        public void RecoveryRejectsUnknownRuleVersionAndLength()
        {
            GameRuleConfig rules = GameRuleConfig.Product(MatchLength.Hanchan);
            byte[] payload = Save(rules.CreateCheatState(), rules);
            byte[] badVersion = (byte[])payload.Clone();
            Array.Copy(BitConverter.GetBytes(GameRuleConfig.CurrentVersion + 1), 0, badVersion, badVersion.Length - 5, 4);
            Assert.Throws<InvalidDataException>(() => PostgresTableHostRegistry.ResolveRecoveryRules(badVersion));
            byte[] badLength = (byte[])payload.Clone();
            badLength[badLength.Length - 1] = byte.MaxValue;
            Assert.Throws<InvalidDataException>(() => PostgresTableHostRegistry.ResolveRecoveryRules(badLength));
        }
    }
}
