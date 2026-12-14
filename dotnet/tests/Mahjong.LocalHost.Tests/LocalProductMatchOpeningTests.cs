#nullable enable
using System;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using Mahjong.Client;
using Mahjong.Domain;
using Mahjong.Domain.Stacking;
using Mahjong.TableRuntime;
using Xunit;

namespace Mahjong.LocalHost.Tests
{
    [Collection("LocalHostSerial")]
    public sealed class LocalProductMatchOpeningTests
    {
        [Fact]
        public async Task MatchRoundAppliesOpeningChoiceAndKeepsTileConservation()
        {
            await using var harness = new P41Harness();
            CancellationToken ct = TestContext.Current.CancellationToken;
            int roundAiCreated = 0;
            var options = new LocalMatchHostOptions
            {
                SaveDirectory = Path.Combine(harness.Root, "product-opening"),
                MatchId = "product-opening",
                OwnerInstanceId = "product-opening-owner",
                Environment = harness.Options.Environment,
                Rules = new MatchRuleConfig(MatchLength.Tonpuusen),
                RoundAiFactory = () =>
                {
                    roundAiCreated++;
                    return new LocalAiOptions();
                }
            };
            LocalMatchCoordinator match = await LocalMatchCoordinator.OpenAsync(options, ct);
            try
            {
                match.ConfigureNextRound("octopus", false, new ShuffleSelection?[]
                {
                    new ShuffleSelection(ShuffleTarget.Kokushi), null, null, null
                });
                LocalMatchRound round = await match.OpenRoundAsync(ct);
                Assert.Equal(1, roundAiCreated);
                await round.Channel.OpenAsync(
                    new TableChannelConnectRequest(round.Ticket, "product-opening-client", null), ct);
                LocalTableRuntime runtime = ((LocalTableChannel)round.Channel).RuntimeForMatch!;
                RoundStateMachine state = runtime.ActorForTest.GetRoundStateForHost();
                Assert.False(state.Spec.ConfirmSeatZeroDraw);
                ConservationReport conservation = TilePositionMap.Validate(state.Tiles);
                Assert.True(conservation.IsValid);
                Assert.Equal(136, conservation.AssignedCount);
                Assert.Equal(90, runtime.ActorForTest.GetCheatLedgerForHost().Balances[0]);
                Assert.Throws<InvalidOperationException>(() =>
                    match.ConfigureNextRound("player", false, null));
                await round.Channel.CloseAsync(
                    new TableChannelCloseReason("TEST_DONE", true), CancellationToken.None);
                LocalMatchRound recovered = await match.OpenRoundAsync(ct);
                Assert.Equal(round.RoundId, recovered.RoundId);
                Assert.Equal(2, roundAiCreated);
            }
            finally
            {
                await match.DisposeAsync();
            }
        }
    }
}
