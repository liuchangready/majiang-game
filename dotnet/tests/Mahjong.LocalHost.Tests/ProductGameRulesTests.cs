using System.IO;
using System.Threading;
using System.Threading.Tasks;
using Mahjong.Client;
using Mahjong.Contracts;
using Mahjong.Domain;
using Mahjong.TableRuntime;
using Xunit;

namespace Mahjong.LocalHost.Tests
{
    [Collection("LocalHostSerial")]
    public sealed class ProductGameRulesTests
    {
        [Theory]
        [InlineData(MatchLength.Tonpuusen)]
        [InlineData(MatchLength.Hanchan)]
        public async Task ProductRulesSurviveMatchAndRoundColdRecovery(MatchLength length)
        {
            await using var harness = new P41Harness();
            CancellationToken ct = TestContext.Current.CancellationToken;
            GameRuleConfig rules = GameRuleConfig.Product(length);
            var options = new LocalMatchHostOptions
            {
                SaveDirectory = Path.Combine(harness.Root, "product-rules"), MatchId = "match",
                Environment = harness.Options.Environment, GameRules = rules
            };
            await using (var match = await LocalMatchCoordinator.OpenAsync(options, ct))
            {
                LocalMatchRound round = await match.OpenRoundAsync(ct);
                await round.Channel.OpenAsync(new TableChannelConnectRequest(round.Ticket, "rules-first", null), ct);
                var capture = await ((LocalTableChannel)round.Channel).RuntimeForMatch!.CaptureRecoveryAsync(ct);
                var saved = TableCheatLedgerCheckpointCodec.Decode(capture.CheatStatePayload);
                Assert.Equal(rules.Version, saved.GameRules!.Version);
                Assert.Equal(length, saved.GameRules.Length);
                Assert.Equal(rules.Economy.InitialPoints, saved.RestoreCheatState().Ledger.BalanceOf(0));
            }
            options.GameRules = null;
            await using (var recovered = await LocalMatchCoordinator.OpenAsync(options, ct))
            {
                LocalMatchRound round = await recovered.OpenRoundAsync(ct);
                await round.Channel.OpenAsync(new TableChannelConnectRequest(round.Ticket, "rules-restored", null), ct);
                var capture = await ((LocalTableChannel)round.Channel).RuntimeForMatch!.CaptureRecoveryAsync(ct);
                Assert.Equal(length, TableCheatLedgerCheckpointCodec.Decode(capture.CheatStatePayload).GameRules!.Length);
            }
            options.GameRules = GameRuleConfig.Product(length == MatchLength.Tonpuusen ? MatchLength.Hanchan : MatchLength.Tonpuusen);
            var error = await Assert.ThrowsAsync<LocalTableException>(async () => await LocalMatchCoordinator.OpenAsync(options, ct));
            Assert.Equal(LocalTableErrorKind.InvalidOptions, error.ErrorKind);
        }

        [Fact]
        public async Task LegacyAndProductMatchesCannotBeConfused()
        {
            await using var harness = new P41Harness();
            CancellationToken ct = TestContext.Current.CancellationToken;
            var options = new LocalMatchHostOptions
            {
                SaveDirectory = Path.Combine(harness.Root, "legacy-rules"), MatchId = "legacy",
                Environment = harness.Options.Environment,
                Rules = new MatchRuleConfig(MatchLength.Tonpuusen, handsPerWind: 2, allowWestExtension: false),
                UseSinglePlayerBudget = true
            };
            await using (await LocalMatchCoordinator.OpenAsync(options, ct)) { }
            options.Rules = null;
            options.UseSinglePlayerBudget = false;
            options.GameRules = GameRuleConfig.Product(MatchLength.Tonpuusen);
            var error = await Assert.ThrowsAsync<LocalTableException>(async () => await LocalMatchCoordinator.OpenAsync(options, ct));
            Assert.Equal(LocalTableErrorKind.InvalidOptions, error.ErrorKind);
        }

        [Theory]
        [InlineData(0, 256)]
        [InlineData(0, -255)]
        [InlineData(4, 99)]
        public async Task MalformedRuleDescriptorCannotSelectAnotherKnownProfile(int offset, int value)
        {
            await using var harness = new P41Harness();
            string path = Path.Combine(harness.Root, "invalid.match");
            var state = LocalMatchState.Create("invalid", null, GameRuleConfig.Product(MatchLength.Hanchan));
            LocalMatchStateCodec.Save(path, state, 0);
            var bytes = File.ReadAllBytes(path);
            System.BitConverter.GetBytes(value).CopyTo(bytes, bytes.Length - 4 - offset);
            // Supply a valid container checksum to exercise the rule decoder itself.
            TablePayloadSha256.Compute(bytes[44..]).ToArray().CopyTo(bytes, 12);
            File.WriteAllBytes(path, bytes);
            // A valid .prev is authoritative when the primary is invalid. Exercise both paths.
            Assert.Equal(MatchLength.Hanchan, LocalMatchStateCodec.Load(path)!.GameRules!.Length);
            File.WriteAllBytes(path, bytes);
            File.WriteAllBytes(path + ".prev", bytes);
            var error = Assert.Throws<LocalTableException>(() => LocalMatchStateCodec.Load(path));
            Assert.Equal(LocalTableErrorKind.CorruptState, error.ErrorKind);
        }

        [Fact]
        public void MatchRuleTrailerRoundTrips()
        {
            GameRuleConfig rules = GameRuleConfig.Product(MatchLength.Hanchan);
            var state = LocalMatchState.Create("rules", null, rules);
            string root = Path.Combine(Path.GetTempPath(), "mj-rules-" + System.Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(root);
            try
            {
                string path = Path.Combine(root, "rules.match");
                LocalMatchStateCodec.Save(path, state, 0);
                var loaded = LocalMatchStateCodec.Load(path)!;
                Assert.Equal(rules.Version, loaded.GameRules!.Version);
                Assert.Equal(rules.Length, loaded.GameRules.Length);
            }
            finally { Directory.Delete(root, true); }
        }
    }
}
