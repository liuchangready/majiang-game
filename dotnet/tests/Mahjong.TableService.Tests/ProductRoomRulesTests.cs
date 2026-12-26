using System;
using System.Threading;
using System.Threading.Tasks;
using Mahjong.Contracts;
using Mahjong.Contracts.Wire;
using Mahjong.Domain;
using Mahjong.Domain.Cheat;
using Mahjong.TableRuntime;
using Mahjong.TableService;
using Xunit;

namespace Mahjong.TableService.Tests
{
    public sealed class ProductRoomRulesTests
    {
        [Theory]
        [InlineData(MatchLength.Tonpuusen, 50)]
        [InlineData(MatchLength.Hanchan, 100)]
        public async Task NewRoomUsesSameRulesInActorAndInitialCheckpoint(MatchLength length, int points)
        {
            GameRuleConfig rules = GameRuleConfig.Product(length);
            var options = new TableServiceOptions { GameRules = rules };
            var registry = new InMemoryTableHostRegistry(options, new WireTableStreamContractCodec(),
                SystemTableClock.Instance, CryptographicTableRoundSource.Instance);
            RoomHost host = registry.GetOrAdd("product-" + length);
            try
            {
                TableCheckpoint checkpoint = (await host.Store.LoadCheckpointAsync(host.RoomId, CancellationToken.None))!;
                TableCheatLedgerCheckpoint cheat = TableCheatLedgerCheckpointCodec.Decode(checkpoint.CheatPayload!);
                Assert.Equal(points, cheat.InitialPoints);
                Assert.Equal(CheatLifecycleMode.RuntimeArming, cheat.RestoreCheatState().LifecycleMode);
                Assert.Equal(length, cheat.GameRules!.Length);
                Assert.Equal(CheatLifecycleMode.RuntimeArming, host.Actor.CheatLifecycleMode);
                Assert.Equal(rules.AutomaticFourWinds, host.Actor.GetRoundStateForHost().Spec.AutomaticFourWinds);
                Assert.Equal(rules.AutomaticFourKans, host.Actor.GetRoundStateForHost().Spec.AutomaticFourKans);
            }
            finally
            {
                await host.Actor.DisposeAsync();
            }
        }

        [Fact]
        public void DefaultIsHanchanAndLegacyCanBeSelectedExplicitly()
        {
            var options = new TableServiceOptions();
            Assert.Equal(MatchLength.Hanchan, options.GameRules.Length);
            options.GameRules = GameRuleConfig.LegacyRemote;
            Assert.Equal(1000, options.GameRules.CreateCheatState().Ledger.BalanceOf(0));
            Assert.Equal(CheatLifecycleMode.Legacy, options.GameRules.CreateCheatState().LifecycleMode);
        }

        [Theory]
        [InlineData(true)]
        [InlineData(false)]
        public async Task MappedRemoteArmUsesRoomLifecycle(bool product)
        {
            GameRuleConfig rules = product ? GameRuleConfig.Product(MatchLength.Hanchan) : GameRuleConfig.LegacyRemote;
            var options = new TableServiceOptions { GameRules = rules };
            var registry = new InMemoryTableHostRegistry(options, new WireTableStreamContractCodec(),
                SystemTableClock.Instance, CryptographicTableRoundSource.Instance);
            RoomHost host = registry.GetOrAdd(product ? "arm-product" : "arm-legacy");
            try
            {
                // A host-level configuration change applies only to subsequently created rooms.
                options.GameRules = product ? GameRuleConfig.LegacyRemote : GameRuleConfig.Product(MatchLength.Tonpuusen);
                long now = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
                await host.Scopes.IssueScopeAsync(new TableScopeRecord(new RequestScopeId("scope-arm"),
                    "account", TableScopeRole.Player, host.RoomId, (ulong)now, (ulong)(now + 60000)));
                var identity = new TableConnectionIdentity("session", host.RoomId, TableAdmissionRole.Player,
                    1, "account", "scope-arm", now, now + 60000, "jti");
                string roundId = host.Actor.GetRoundStateForHost().RoundId;
                BusinessPayload payload = CommandPayloadFactory.ArmDrawCheat(roundId,
                    (uint)ArmedDrawCheatKind.SleeveBloom, 0, 1);
                var envelope = new Envelope
                {
                    MessageType = MessageType.Command, SessionId = "session", RoomId = host.RoomId,
                    SeatId = 1, RequestId = "arm", BindingEpoch = 1, OwnerEpoch = 1, ControlEpoch = 0,
                    Command = new Command
                    {
                        Type = (Mahjong.Contracts.Wire.CommandType)(int)Mahjong.Contracts.CommandKind.ArmDrawCheat,
                        ExpectedStateVersion = 0,
                        CanonicalPayload = Google.Protobuf.ByteString.CopyFrom(payload.AsSpan().ToArray())
                    }
                };
                var route = Assert.IsType<TableCommandRoute.CheatCommand>(TableCommandMapper.Map(
                    identity, envelope, host.OwnerEpoch, 0, options, roundId));
                TableOperationResult result = await host.Actor.SubmitCheatAsync(route.Envelope, CancellationToken.None);
                if (product)
                    Assert.True(result.Status == TableOperationStatus.Accepted, result.ReasonCode + " " + result.Detail);
                else
                    Assert.Equal("CHEAT_UNSUPPORTED_LIFECYCLE_MODE", result.ReasonCode);
            }
            finally
            {
                await host.Actor.DisposeAsync();
            }
        }
    }
}
