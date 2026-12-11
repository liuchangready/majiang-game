using System;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Threading.Tasks;
using Mahjong.Ai;
using Mahjong.Domain;
using Mahjong.Domain.Cheat;
using Mahjong.TableRuntime;
using Xunit;

namespace Mahjong.LocalHost.Tests
{
    [Collection("LocalHostSerial")]
    public sealed class LocalMortalRequestSourceTests
    {
        [Fact]
        public async Task StoredOpeningIsBoundToRoundAndLegacyFormatRemainsReadable()
        {
            await using var harness = new P41Harness();
            harness.Options.AutoPlay = false;
            harness.Options.SeatPlan = LocalTableSeatPlan.FromHumanSeats(Array.Empty<int>());
            LocalMortalOrdinaryPolicy NewPolicy() => new LocalMortalOrdinaryPolicy(
                Path.Combine(harness.Root, "missing-python"), Path.Combine(harness.Root, "missing-worker"), Path.Combine(harness.Root, "missing-model"));
            harness.Options.Ai = new LocalAiOptions { ProfileId = LocalAiProfiles.Basic, OrdinaryPolicy = NewPolicy() };
            using var bound = new System.Threading.CancellationTokenSource(TimeSpan.FromSeconds(30));
            await using (LocalTableRoom room = await LocalTableHost.OpenRoomAsync(harness.Options, bound.Token))
            {
                LocalTableRuntime runtime = room.AuthorityForTest!;
                RoundStateMachine round = runtime.ActorForTest.GetRoundStateForHost();
                TableCheckpoint checkpoint = (await runtime.StoreForTest.LoadCheckpointAsync(harness.Options.RoomId, bound.Token))!;
                Assert.Equal(round.Tiles.DrawnTile!.Value.Tile, runtime.StoreForTest.MortalOpeningDealerDraw(checkpoint, round));
            }
            LocalSave save = LocalSaveCodec.DecodeEnvelope(File.ReadAllBytes(harness.SavePath));
            Assert.Equal(2, save.FileFormatVersion);
            Assert.NotNull(save.MortalOpeningRoundId);
            Assert.True(save.MortalOpeningDealerDraw.HasValue);
            save.MortalOpeningRoundId = "foreign-round";
            File.WriteAllBytes(harness.SavePath, LocalSaveCodec.EncodeEnvelope(save));
            harness.Options.Ai.OrdinaryPolicy = NewPolicy();
            await using (LocalTableRoom reopened = await LocalTableHost.OpenRoomAsync(harness.Options, bound.Token))
            {
                LocalTableRuntime runtime = reopened.AuthorityForTest!;
                RoundStateMachine round = runtime.ActorForTest.GetRoundStateForHost();
                TableCheckpoint checkpoint = (await runtime.StoreForTest.LoadCheckpointAsync(harness.Options.RoomId, bound.Token))!;
                Assert.Null(runtime.StoreForTest.MortalOpeningDealerDraw(checkpoint, round));
            }
            LocalSave legacy = LocalSaveCodec.DecodeEnvelope(File.ReadAllBytes(harness.SavePath));
            legacy.FileFormatVersion = 1;
            LocalSave restored = LocalSaveCodec.DecodeEnvelope(LocalSaveCodec.EncodeEnvelope(legacy));
            Assert.Equal(1, restored.FileFormatVersion);
            Assert.Null(restored.MortalOpeningRoundId);
            Assert.Null(restored.MortalOpeningDealerDraw);
        }

        [Fact]
        public void SeatRequestsHideOtherStartingHandsAndDrawsAndUseRealOpeningScores()
        {
            RoundStateMachine opening = NewOpening();
            var source = new LocalMortalRequestSource(opening);
            RoundTransition discard = opening.Execute(RoundCommand.Discard(opening.RoundId, 0, opening.Tiles.DrawnTile!.Value.Tile));
            Assert.True(discard.IsAccepted, discard.Error?.ToString());
            RoundStateMachine current = discard.State!;
            Assert.Equal(1, current.CurrentSeat);
            string request = source.Capture(current, Observation(current, 1));
            using JsonDocument document = JsonDocument.Parse(request);
            JsonElement root = document.RootElement;
            Assert.Equal(new[] { "seat", "events", "options", "own", "red" }, root.EnumerateObject().Select(x => x.Name));
            JsonElement start = root.GetProperty("events")[0];
            Assert.Equal("S", start.GetProperty("bakaze").GetString());
            Assert.Equal(2, start.GetProperty("honba").GetInt32());
            Assert.Equal(1, start.GetProperty("kyotaku").GetInt32());
            Assert.Equal(new long[] { 31000, 22000, 24000, 22000 }, start.GetProperty("scores").EnumerateArray().Select(x => x.GetInt64()));
            JsonElement hands = start.GetProperty("tehais");
            for (int seat = 0; seat < 4; seat++)
            {
                Assert.Equal(13, hands[seat].GetArrayLength());
                foreach (JsonElement tile in hands[seat].EnumerateArray())
                    if (seat == 1) Assert.NotEqual("?", tile.GetString());
                    else Assert.Equal("?", tile.GetString());
            }
            JsonElement[] draws = root.GetProperty("events").EnumerateArray().Where(x => x.GetProperty("type").GetString() == "tsumo").ToArray();
            Assert.Equal(2, draws.Length);
            Assert.Equal(0, draws[0].GetProperty("actor").GetInt32());
            Assert.Equal("?", draws[0].GetProperty("pai").GetString());
            Assert.Equal(1, draws[1].GetProperty("actor").GetInt32());
            Assert.NotEqual("?", draws[1].GetProperty("pai").GetString());

            string other = source.Capture(current, Observation(current, 2));
            using JsonDocument otherDocument = JsonDocument.Parse(other);
            JsonElement otherStart = otherDocument.RootElement.GetProperty("events")[0].GetProperty("tehais");
            Assert.All(otherStart[1].EnumerateArray(), tile => Assert.Equal("?", tile.GetString()));
            Assert.All(otherStart[2].EnumerateArray(), tile => Assert.NotEqual("?", tile.GetString()));
            Assert.Equal("?", otherDocument.RootElement.GetProperty("events")[3].GetProperty("pai").GetString());
        }

        [Fact]
        public void CompactedRoundReconstructsOnlyEachSeatOpeningAndRejectsMissingOrWrongFact()
        {
            RoundStateMachine opening = NewOpening();
            TileId dealerDraw = opening.Tiles.DrawnTile!.Value.Tile;
            var original = new LocalMortalRequestSource(opening);
            RoundTransition discard = opening.Execute(RoundCommand.Discard(opening.RoundId, 0, dealerDraw));
            Assert.True(discard.IsAccepted, discard.Error?.ToString());
            RoundStateMachine checkpoint = discard.State!;
            var reconstructed = new LocalMortalRequestSource(checkpoint, dealerDraw);
            for (int seat = 0; seat < 4; seat++)
            {
                using JsonDocument expected = JsonDocument.Parse(original.Capture(checkpoint, Observation(checkpoint, seat)));
                using JsonDocument actual = JsonDocument.Parse(reconstructed.Capture(checkpoint, Observation(checkpoint, seat)));
                JsonElement expectedStart = expected.RootElement.GetProperty("events")[0];
                JsonElement actualStart = actual.RootElement.GetProperty("events")[0];
                for (int owner = 0; owner < 4; owner++)
                    Assert.Equal(expectedStart.GetProperty("tehais")[owner].EnumerateArray().Select(x => x.GetString()).OrderBy(x => x),
                        actualStart.GetProperty("tehais")[owner].EnumerateArray().Select(x => x.GetString()).OrderBy(x => x));
                Assert.Equal(expected.RootElement.GetProperty("events")[1].GetRawText(), actual.RootElement.GetProperty("events")[1].GetRawText());
            }
            Assert.Equal("OPENING_UNAVAILABLE", Assert.Throws<TableAiRequestCaptureException>(
                () => new LocalMortalRequestSource(checkpoint).Capture(checkpoint, Observation(checkpoint, 1))).Reason);
            TileId wrong = opening.Tiles.TilesInZone(TileZone.Wall).First();
            Assert.Equal("OPENING_UNAVAILABLE", Assert.Throws<TableAiRequestCaptureException>(
                () => new LocalMortalRequestSource(checkpoint, wrong).Capture(checkpoint, Observation(checkpoint, 1))).Reason);
        }

        [Fact]
        public void TileMarkChangesNoSeatRequestAndDoesNotExposeItsPrivateData()
        {
            RoundStateMachine initial = NewOpening();
            var source = new LocalMortalRequestSource(initial);
            string before = source.Capture(initial, Observation(initial, 1));
            CheatState cheat = LocalSnapshotFacts.InitialCheatState;
            TileMarkTransition registered = cheat.TileMarks.RegisterDealtRound(initial.RoundId);
            Assert.True(registered.Success);
            cheat = cheat.WithTileMarks(registered.State);
            var context = new CheatTurnContext(0, initial.Phase, false, new[] { false, false, false, false },
                0, initial.RoundId, cheat.TileMarks.DealtRoundOrdinal, SleeveBloomDrawKind.DealExtra, 0);
            var command = new RoundCheatCommand(initial.RoundId, 0, RoundCheatAction.SubmitTileMark, "mark-request",
                RoundCheatPayload.TileMark("private-mark-name", initial.Tiles.TilesInZone(TileZone.Hand, 0).Take(4).ToArray()));
            RoundCheatPreparation prepared = RoundCheatTransition.Prepare(initial, cheat, command, context,
                LocalSnapshotFacts.CheatEconomy, LocalSnapshotFacts.SleeveBloom);
            Assert.True(prepared.IsReady, prepared.Message);
            RoundTransition installed = initial.Install(prepared.Change!.RoundChange);
            Assert.True(installed.IsAccepted, installed.Error?.ToString());
            Assert.Contains(installed.State!.Events, e => e.Type == RoundEventType.CheatApplied && e.Detail == "SubmitTileMark:OK");
            string after = source.Capture(installed.State, Observation(installed.State, 1));
            Assert.Equal(before, after);
            Assert.DoesNotContain("private-mark-name", after);
            Assert.DoesNotContain("SubmitTileMark", after);
        }

        [Fact]
        public void SleeveOfferAndLiveDrawReplacementArePrivateButPastReplacementFallsBack()
        {
            RoundStateMachine initial = NewOpening();
            var source = new LocalMortalRequestSource(initial);
            RoundTransition discarded = initial.Execute(RoundCommand.Discard(initial.RoundId, 0, initial.Tiles.DrawnTile!.Value.Tile));
            Assert.True(discarded.IsAccepted, discarded.Error?.ToString());
            RoundStateMachine current = discarded.State!;
            CheatState cheat = LocalSnapshotFacts.InitialCheatState;
            TileMarkTransition registered = cheat.TileMarks.RegisterDealtRound(initial.RoundId);
            Assert.True(registered.Success);
            cheat = cheat.WithTileMarks(registered.State);
            var context = new CheatTurnContext(1, current.Phase, false, new[] { false, false, false, false },
                1, initial.RoundId, cheat.TileMarks.DealtRoundOrdinal, SleeveBloomDrawKind.Normal, 0);
            var command = new RoundCheatCommand(initial.RoundId, 1, RoundCheatAction.SubmitSleeveBloom, "private-offer-request",
                RoundCheatPayload.SleeveBloom());
            RoundCheatPreparation prepared = RoundCheatTransition.Prepare(current, cheat, command, context,
                LocalSnapshotFacts.CheatEconomy, LocalSnapshotFacts.SleeveBloom);
            Assert.True(prepared.IsReady, prepared.Message);
            RoundTransition installed = current.Install(prepared.Change!.RoundChange);
            Assert.True(installed.IsAccepted, installed.Error?.ToString());
            foreach (int seat in new[] { 1, 2 })
            {
                string before = source.Capture(current, Observation(current, seat));
                string after = source.Capture(installed.State!, Observation(installed.State!, seat));
                Assert.Equal(before, after);
                Assert.DoesNotContain("private-offer-request", after);
                Assert.DoesNotContain("SubmitSleeveBloom", after);
            }
            var offered = prepared.Change.CheatState.SleeveBloom.ImmediateOffer;
            Assert.NotNull(offered);
            var choice = new RoundCheatCommand(initial.RoundId, 1, RoundCheatAction.SubmitSleeveBloomChoice,
                "private-choice-request", RoundCheatPayload.SleeveBloomChoice(offered!.OfferId, SleeveBloomKeep.Second));
            RoundCheatPreparation selected = RoundCheatTransition.Prepare(installed.State!, prepared.Change.CheatState,
                choice, context, LocalSnapshotFacts.CheatEconomy, LocalSnapshotFacts.SleeveBloom);
            Assert.True(selected.IsReady, selected.Message);
            RoundTransition changed = installed.State!.Install(selected.Change!.RoundChange);
            Assert.True(changed.IsAccepted, changed.Error?.ToString());
            TileId replacement = changed.State!.Tiles.DrawnTile!.Value.Tile;
            Assert.NotEqual(current.Tiles.DrawnTile!.Value.Tile, replacement);
            foreach (int seat in new[] { 1, 2 })
            {
                string projected = source.Capture(changed.State, Observation(changed.State, seat));
                using JsonDocument document = JsonDocument.Parse(projected);
                JsonElement lastDraw = document.RootElement.GetProperty("events").EnumerateArray()
                    .Last(e => e.GetProperty("type").GetString() == "tsumo");
                Assert.Equal(1, lastDraw.GetProperty("actor").GetInt32());
                Assert.Equal(seat == 1 ? TileName(replacement) : "?", lastDraw.GetProperty("pai").GetString());
                Assert.DoesNotContain("private-offer-request", projected);
                Assert.DoesNotContain("private-choice-request", projected);
            }
            RoundTransition afterDiscard = changed.State.Execute(RoundCommand.Discard(initial.RoundId, 1, replacement));
            Assert.True(afterDiscard.IsAccepted, afterDiscard.Error?.ToString());
            TableAiRequestCaptureException error = Assert.Throws<TableAiRequestCaptureException>(
                () => source.Capture(afterDiscard.State!, Observation(afterDiscard.State!, 1)));
            Assert.Equal("CHEAT_HISTORY", error.Reason);
            Assert.DoesNotContain("private-offer-request", error.Message);
            Assert.DoesNotContain("private-choice-request", error.Message);
        }

        private static string TileName(TileId tile)
        {
            int type = tile.Suit == TileSuit.Sou ? tile.TypeIndex + 9 : tile.Suit == TileSuit.Pin ? tile.TypeIndex - 9 : tile.TypeIndex;
            return tile.IsHonor ? new[] { "E", "S", "W", "N", "P", "F", "C" }[type - 27] :
                tile.Rank + "mps"[type / 9].ToString() + (tile.IsRedFive ? "r" : "");
        }

        private static RoundStateMachine NewOpening()
        {
            const string roundId = "source-projection-test";
            TilePositionMap map = TilePositionMap.CreateDealt(RecordedRandomDraw.Standard(roundId), 0);
            var spec = new RoundSpec(roundId, 0, 2, 2, 2, new long[] { 31000, 22000, 24000, 22000 }, 1);
            return RoundStateMachine.CreateDealt(spec, map);
        }

        private static AiObservation Observation(RoundStateMachine round, int seat)
        {
            TileId? drawn = round.Tiles.DrawnTile.HasValue && round.Tiles.DrawnTile.Value.Seat == seat
                ? round.Tiles.DrawnTile.Value.Tile : (TileId?)null;
            return new AiObservation("source-test", new DecisionKey(round.RoundId, seat, "decision"), 0, round.Version, 10000,
                round.Phase, round.DealerSeat, round.RoundWind, round.RoundNumber, round.HonbaSticks, round.RiichiSticks,
                round.Tiles.WallRemaining, round.Tiles.TilesInZone(TileZone.Hand, seat), drawn,
                Array.Empty<AiVisibleMeld>(), Array.Empty<AiVisibleMeld>(), Array.Empty<AiVisibleDiscard>(),
                round.Tiles.DoraIndicators, round.Scores, new[] { new LegalActionOption(LegalActionKind.Pass, seat) });
        }
    }
}
