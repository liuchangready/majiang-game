using System;
using Mahjong.Domain.Cheat;
using Xunit;

namespace Mahjong.Domain.Tests
{
    public class SeatCharactersTests
    {
        [Fact]
        public void ConfigurationIsImmutableAndSupportsDuplicates()
        {
            var ids = new[] { "player", "octopus", "octopus", "snail" };
            var characters = new SeatCharacters(ids);
            ids[1] = "player";
            Assert.Equal("octopus", characters.ForSeat(1));
            Assert.Equal(8, characters.SnailSeatMask);
            Assert.Equal(characters, new SeatCharacters(new[] { "player", "octopus", "octopus", "snail" }));
            Assert.Throws<ArgumentException>(() => new SeatCharacters(new[] { "player" }));
            Assert.Throws<ArgumentOutOfRangeException>(() => new SeatCharacters(new[] { "player", "bad", "player", "player" }));
            Assert.Throws<ArgumentOutOfRangeException>(() => characters.ForSeat(4));
        }

        [Fact]
        public void LegacyInferenceAndCopiesPreserveFingerprintsAndAssignments()
        {
            CheatState original = CheatTestBench.InitialState();
            CheatState defaultExplicit = original.WithSeatCharacters(new SeatCharacters(new[] { "player", "player", "player", "player" }));
            Assert.Equal(original.Fingerprint, defaultExplicit.Fingerprint);
            CheatState configured = original.WithSeatCharacters(new SeatCharacters(new[] { "player", "octopus", "octopus", "snail" }));
            Assert.NotEqual(original.Fingerprint, configured.Fingerprint);
            Assert.Equal(8, configured.TileMarks.SnailSeatMask);
            Assert.Equal(configured.Fingerprint, configured.WithLedger(configured.Ledger).Fingerprint);
            Assert.Equal(configured.Fingerprint, configured.WithTileMarks(configured.TileMarks).Fingerprint);
            Assert.Equal(configured.Fingerprint, configured.WithSleeveBloom(configured.SleeveBloom).Fingerprint);
            Assert.Equal(configured.Fingerprint, configured.WithBeamSwap(configured.BeamSwap).Fingerprint);
            Assert.Equal(configured.Fingerprint, configured.WithArming(configured.Arming).Fingerprint);
            Assert.Equal(configured.Fingerprint, configured.WithLifecycleMode(configured.LifecycleMode).Fingerprint);
            Assert.Equal("octopus", configured.WithPlayerCharacter("owl").SeatCharacters.ForSeat(2));
            var legacy = SeatCharacters.FromLegacy("player", new TileMarkState(snailSeatMask: 2, skunkSeatMask: 4, owlSeatMask: 8));
            Assert.Equal(new[] { "player", "snail", "skunk", "owl" }, legacy.Ids);
            Assert.Equal("octopus", SeatCharacters.FromLegacy("octopus", new TileMarkState(snailSeatMask: 1)).ForSeat(0));
            Assert.Throws<ArgumentException>(() => new CheatState(original.Ledger, original.TileMarks,
                original.SleeveBloom, original.BeamSwap, seatCharacters: configured.SeatCharacters));
        }

        [Theory]
        [InlineData(0)]
        [InlineData(1)]
        [InlineData(2)]
        [InlineData(3)]
        public void NormalDrawUsesActingSeatsCharacterAndStableRequest(int seat)
        {
            string[] ids = { "player", "player", "player", "player" };
            ids[seat] = "octopus";
            CheatState octopus = CheatTestBench.InitialState().WithSeatCharacters(new SeatCharacters(ids));
            TilePositionMap map = CheatTestBench.OpeningAfterNormalDraw(seat, out _, out _);
            CheatTurnContext context = CheatTestBench.Context(seat, RoundPhase.CheatWindow, SleeveBloomDrawKind.Normal);
            string request = "";
            for (int i = 0; i < 10000; i++)
            {
                request = "seat-hit-" + i;
                if (PlayerCharacterRules.GrantsThirdSleeveCandidate("octopus", 1, CheatTestBench.RoundId, seat, 1, request)) break;
            }
            CheatTransition hit = CheatSubmission.ActivateSleeveBloom(octopus, map, context, CheatTestBench.Economy(), CheatTestBench.Sleeve(), seat, request);
            CheatTransition replay = CheatSubmission.ActivateSleeveBloom(octopus, map, context, CheatTestBench.Economy(), CheatTestBench.Sleeve(), seat, request);
            CheatTransition basic = CheatSubmission.ActivateSleeveBloom(CheatTestBench.InitialState(), map, context, CheatTestBench.Economy(), CheatTestBench.Sleeve(), seat, request);
            Assert.True(hit.Success, hit.Message);
            Assert.True(replay.Success, replay.Message);
            Assert.True(basic.Success, basic.Message);
            Assert.NotNull(hit.State!.SleeveBloom.ImmediateOffer!.ThirdTile);
            Assert.Equal(hit.State.SleeveBloom.ImmediateOffer.ThirdTile, replay.State!.SleeveBloom.ImmediateOffer!.ThirdTile);
            Assert.Null(basic.State!.SleeveBloom.ImmediateOffer!.ThirdTile);
        }

        [Theory]
        [InlineData(1)]
        [InlineData(2)]
        [InlineData(3)]
        public void LegacyOffTurnUsesActingSeat(int seat)
        {
            string[] ids = { "player", "octopus", "octopus", "octopus" };
            CheatState state = CheatTestBench.InitialState().WithSeatCharacters(new SeatCharacters(ids));
            state = state.WithSleeveBloom(state.SleeveBloom.WithOpenedWindow(seat, 1, out string window));
            string request = "";
            for (int i = 0; i < 10000; i++)
            {
                request = "off-turn-hit-" + i;
                if (PlayerCharacterRules.GrantsThirdSleeveCandidate("octopus", 1, CheatTestBench.RoundId, seat, 1, request)) break;
            }
            var result = CheatSubmission.ActivateOffTurnSleeveBloom(state, CheatTestBench.CraftedOpening(),
                CheatTestBench.Context(0, RoundPhase.Discard, SleeveBloomDrawKind.DealExtra),
                CheatTestBench.Economy(), CheatTestBench.Sleeve(), seat, request, window);
            Assert.True(result.Success, result.Message);
            Assert.NotNull(result.State!.SleeveBloom.OffTurnOfferFor(seat)!.ThirdTile);
        }
    }
}
