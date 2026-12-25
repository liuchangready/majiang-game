using System;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Mahjong.Ai;
using Mahjong.Domain;
using Xunit;

namespace Mahjong.TableRuntime.Tests
{
    public sealed class P2SeatAnalysisTests
    {
        private static CancellationToken Stop => TestContext.Current.CancellationToken;

        // Fix only the seats and indicator needed by a case. Every exchange preserves 136 IDs.
        private static RoundStateMachine Deal(int[] dealer, int indicator, params int[] caller)
        {
            var spec = P31Fixtures.Dealt("analysis").Spec;
            var ordered = RecordedRandomDraw.Standard("layout");
            var slots = TilePositionMap.CreateDealt(ordered, 0);
            var wall = ordered.WallOrder.ToArray();
            void Place(int index, int id)
            {
                int from = Array.IndexOf(wall, new TileId(id));
                (wall[index], wall[from]) = (wall[from], wall[index]);
            }

            for (int i = 0; i < dealer.Length; i++)
                Place(slots.TileAt(TilePosition.Hand(0, i)).Value, dealer[i]);
            for (int i = 0; i < caller.Length; i++)
                Place(slots.TileAt(TilePosition.Hand(1, i)).Value, caller[i]);
            Place(slots.DoraIndicators[0].Value, indicator);
            var dealt = TilePositionMap.CreateDealt(RecordedRandomDraw.Create("test", wall), 0);
            return RoundStateMachine.CreateDealt(spec, dealt);
        }

        private static RoundStateMachine Step(RoundStateMachine current, RoundCommand command)
        {
            var next = current.Execute(command);
            Assert.True(next.IsAccepted, next.Error?.Message);
            return next.State!;
        }

        private static async Task<SeatFrame> Capture(RoundStateMachine round, int seat,
            params LegalActionOption[] choices)
        {
            var clock = new ManualTableClock { Now = 1000 };
            var port = new RecordingCommitPort();
            var options = new TableActorOptions
            {
                RoomId = "p2",
                InitialControllers = P31Fixtures.Controllers(SeatControllerKind.Computer),
                DecisionClockConfig = new DecisionClockConfig(1000, 0, ReserveScope.Round)
            };
            await using var actor = new TableActor(options, round, port, clock, new RecordingPublicationSink(port));
            var draw = round.Tiles.DrawnTile;
            var pending = new PendingDecision(new DecisionKey(round.RoundId, seat, "current"),
                0, choices, draw?.Seat == seat ? draw.Value.Tile : (TileId?)null);
            Assert.Equal(TableOperationStatus.Configured, (await actor.OpenDecisionAsync(pending, Stop)).Status);
            var result = await actor.CaptureAiSeatFrameAsync(seat, Stop);
            Assert.True(result.IsCaptured, result.ReasonCode);
            Assert.Empty(port.Requests);
            return result.Frame!;
        }

        [Fact]
        public async Task GoalAfterDiscardCannotReuseTheDiscardOrTheIndicator()
        {
            // Three white dragons in hand, the last one is a revealed indicator.
            var start = Deal(new[] { 124, 125, 126, 128, 129, 132, 0, 4, 8, 36, 40, 44, 72, 76 }, 127);
            var frame = await Capture(start, 0,
                new LegalActionOption(LegalActionKind.Discard, 0, new TileId(124)),
                new LegalActionOption(LegalActionKind.Discard, 0, new TileId(72)));
            var before = GoalAnalyzer.Analyze(frame, Stop);
            Assert.True(before.BigThreeDragons.IsFeasible);
            Assert.Equal(3, before.BigThreeDragons.Gap);
            var broken = GoalAnalyzer.AnalyzeDiscard(frame, 0, Stop);
            Assert.Equal(4, broken.BigThreeDragons.Gap);
            Assert.False(broken.BigThreeDragons.IsFeasible);
            var preserved = GoalAnalyzer.AnalyzeDiscard(frame, 1, Stop);
            Assert.Equal(3, preserved.BigThreeDragons.Gap);
            Assert.True(preserved.BigThreeDragons.IsFeasible);
            Assert.Equal(before.PinFlush.Gap, preserved.PinFlush.Gap);
            Assert.Equal(before.SouFlush.Gap - 1, preserved.SouFlush.Gap);
            Assert.Equal(before.ManFlush.Gap - 1, preserved.ManFlush.Gap);
            Assert.Equivalent(before, GoalAnalyzer.Analyze(frame, Stop), strict: true);
        }

        [Fact]
        public async Task AllDiscardResultsMatchExplicitPerDrawEvaluation()
        {
            int[] opening = { 0, 4, 8, 16, 32, 36, 41, 49, 52, 72, 80, 96, 121, 132 };
            var round = Deal(opening, 123);
            var choices = opening.Select(t => new LegalActionOption(LegalActionKind.Discard, 0, new TileId(t))).ToArray();
            var frame = await Capture(round, 0, choices);
            var results = HandAnalyzer.Analyze(frame, Stop);
            Assert.Equal(choices.Length, results.DiscardCandidates.Count);
            var counts = new int[34];
            foreach (TileId tile in frame.Observation.MyHandTileIds)
                counts[ModelTileMapping.FromTile(tile)]++;
            foreach (var choice in results.DiscardCandidates)
            {
                int removed = ModelTileMapping.FromTile(choice.Tile);
                counts[removed]--;
                int baseline = HandAnalyzer.CalculateShanten(counts, 0, Stop).Minimum;
                Assert.Equal(baseline, choice.Shanten.Minimum);
                var expected = new System.Collections.Generic.List<(int, int)>();
                for (int i = 0; i < 34; ++i)
                {
                    int left = 4 - frame.VisibleCounts[i];
                    if (left <= 0) continue;
                    counts[i]++;
                    if (HandAnalyzer.CalculateShanten(counts, 0, Stop).Minimum < baseline)
                        expected.Add((i, left));
                    counts[i]--;
                }
                Assert.Equal(expected, choice.Draws.Tiles.Select(t => (t.ModelType, t.RemainingUpperBound)));
                Assert.Equal(expected.Sum(x => x.Item2), choice.Draws.TotalRemainingUpperBound);
                counts[removed]++;
            }
        }

        [Fact]
        public async Task DiscardAndRiichiShareShapeButKeepEntityOrderAndDoNotReturnDiscardToWall()
        {
            // 123m 123s 123p EEE 55m. Red 5m was drawn, one more 5m is the indicator.
            var round = Deal(new[] { 0, 4, 8, 36, 40, 44, 72, 76, 80, 108, 109, 110, 16, 19 }, 17);
            var frame = await Capture(round, 0,
                new LegalActionOption(LegalActionKind.Riichi, 0, new TileId(19), "riichi-red"),
                new LegalActionOption(LegalActionKind.Tsumo, 0, new TileId(19), "win"),
                new LegalActionOption(LegalActionKind.Discard, 0, new TileId(16), "discard-plain"),
                new LegalActionOption(LegalActionKind.Discard, 0, new TileId(19), "discard-red"));
            int[] visible = frame.VisibleCounts.ToArray();
            var result = HandAnalyzer.Analyze(frame, Stop);
            Assert.Equal(-1, result.Shanten.Minimum);
            Assert.Null(result.Draws);
            Assert.Equal(new[] { 0, 2, 3 }, result.DiscardCandidates.Select(c => c.CandidateIndex));
            Assert.Equal(new[] { 19, 16, 19 }, result.DiscardCandidates.Select(c => c.Tile.Value));
            Assert.Equal(new[] { true, false, true }, result.DiscardCandidates.Select(c => c.IsRedFive));
            foreach (var choice in result.DiscardCandidates)
            {
                Assert.Same(frame.Observation.LegalActions[choice.CandidateIndex], choice.Action);
                Assert.Equal(0, choice.Shanten.Minimum);
                var wait = Assert.Single(choice.Draws.Tiles);
                Assert.Equal(4, wait.ModelType);
                Assert.Equal(1, wait.RemainingUpperBound);
                Assert.Equal(0, wait.RedFiveRemainingUpperBound);
                Assert.Equal(1, wait.NonRedRemainingUpperBound);
                Assert.Equal(1, choice.Draws.TotalRemainingUpperBound);
            }
            Assert.Equal(visible, frame.VisibleCounts);
            Assert.Equal(14, frame.Observation.MyHandTileIds.Count);
        }

        [Theory]
        [InlineData(17, 1)]
        [InlineData(19, 0)]
        public async Task FiveWaitTracksWhetherTheRedCopyIsStillUnseen(int indicator, int redRemaining)
        {
            var start = Deal(new[] { 0, 4, 8, 36, 40, 44, 72, 76, 80, 108, 109, 110, 16, 105 }, indicator);
            var frame = await Capture(start, 0, new LegalActionOption(LegalActionKind.Discard, 0, new TileId(105)));
            var cut = Assert.Single(HandAnalyzer.Analyze(frame, Stop).DiscardCandidates);
            var wait = Assert.Single(cut.Draws.Tiles);
            Assert.Equal(4, wait.ModelType);
            Assert.Equal(2, wait.RemainingUpperBound);
            Assert.Equal(redRemaining, wait.RedFiveRemainingUpperBound);
            Assert.Equal(2 - redRemaining, wait.NonRedRemainingUpperBound);
        }

        [Fact]
        public async Task ClosedKanUsesOneGroupAndFourEntities()
        {
            var start = Deal(new[] { 124, 125, 126, 127, 0, 4, 8, 36, 40, 44, 72, 76, 80, 108 }, 120);
            var after = Step(start, RoundCommand.ClosedKan(start.RoundId, 0,
                new TileId(124), new TileId(125), new TileId(126), new TileId(127)));
            var draw = after.Tiles.DrawnTile!.Value.Tile;
            var frame = await Capture(after, 0, new LegalActionOption(LegalActionKind.Discard, 0, draw));
            var cut = Assert.Single(HandAnalyzer.Analyze(frame, Stop).DiscardCandidates);
            Assert.Equal(0, cut.Shanten.Standard);
            Assert.Null(cut.Shanten.SevenPairs);
            Assert.Null(cut.Shanten.ThirteenOrphans);
            Assert.Equal(27, Assert.Single(cut.Draws.Tiles).ModelType);
            var goals = GoalAnalyzer.AnalyzeDiscard(frame, 0, Stop);
            Assert.Equal(6, goals.BigThreeDragons.Gap);
            Assert.False(goals.BigFourWinds.IsFeasible);
        }

        [Fact]
        public async Task PublicPonExhaustsTheWaitWithoutChangingConcealedTenpai()
        {
            var start = Deal(new[] { 0, 4, 8, 36, 40, 44, 72, 76, 80, 108, 109, 110, 16, 19 }, 100, 17, 18);
            var response = Step(start, RoundCommand.Discard(start.RoundId, 0, new TileId(19), new[] { 1 }));
            var pon = Step(response, RoundCommand.Pon(start.RoundId, 1, new TileId(19), new TileId(17), new TileId(18)));
            TileId discarded = pon.Tiles.TilesInZone(TileZone.Hand, 1)[0];
            var next = Step(pon, RoundCommand.Discard(start.RoundId, 1, discarded, new[] { 0 }));
            var frame = await Capture(next, 0, new LegalActionOption(LegalActionKind.Pass, 0));
            Assert.Equal(4, frame.VisibleCounts[4]);
            var result = HandAnalyzer.Analyze(frame, Stop);
            Assert.Equal(0, result.Shanten.Minimum);
            Assert.Empty(result.DiscardCandidates);
            Assert.NotNull(result.Draws);
            Assert.Empty(result.Draws.Tiles);
            Assert.Equal(0, result.Draws.TotalRemainingUpperBound);
        }

        [Fact]
        public async Task OwnPonPreventsWaitingForAFifthEast()
        {
            // Three completed sets plus the fourth East after pon and discard.
            var start = Deal(new[] { 108 }, 104, 109, 110, 111, 0, 1, 2, 36, 37, 38, 72, 73, 74, 32);
            var offered = Step(start, RoundCommand.Discard(start.RoundId, 0, new TileId(108), new[] { 1 }));
            var pon = Step(offered, RoundCommand.Pon(start.RoundId, 1, new TileId(108), new TileId(109), new TileId(110)));
            var frame = await Capture(pon, 1, new LegalActionOption(LegalActionKind.Discard, 1, new TileId(32)));
            var choice = Assert.Single(HandAnalyzer.Analyze(frame, Stop).DiscardCandidates);
            Assert.Equal(1, choice.Shanten.Standard);
            Assert.Equal(1, choice.Shanten.Minimum);
            Assert.Null(choice.Shanten.SevenPairs);
            Assert.Null(choice.Shanten.ThirteenOrphans);
            Assert.DoesNotContain(choice.Draws.Tiles, t => t.ModelType == 27);
            var goals = GoalAnalyzer.Analyze(frame, Stop);
            Assert.False(goals.ManFlush.IsFeasible);
            Assert.False(goals.ThirteenOrphans.IsFeasible);
            Assert.Equal(9, goals.BigFourWinds.Gap);
        }

        [Fact]
        public async Task KokushiThirteenSidedWaitUsesOnlyRemainingVisibleUpperBounds()
        {
            var start = Deal(new[] { 0, 32, 36, 68, 72, 104, 108, 112, 116, 120, 124, 128, 132, 1 }, 2);
            var frame = await Capture(start, 0, new LegalActionOption(LegalActionKind.Discard, 0, new TileId(1)));
            var selected = Assert.Single(HandAnalyzer.Analyze(frame, Stop).DiscardCandidates);
            Assert.Equal(0, selected.Shanten.ThirteenOrphans);
            Assert.Equal(13, selected.Draws.Tiles.Count);
            Assert.Equal(37, selected.Draws.TotalRemainingUpperBound);
            Assert.Equal(1, selected.Draws.Tiles.Single(t => t.ModelType == 0).RemainingUpperBound);
            Assert.Equal(0, GoalAnalyzer.Analyze(frame, Stop).ThirteenOrphans.Gap);
            Assert.Equal(1, GoalAnalyzer.AnalyzeDiscard(frame, 0, Stop).ThirteenOrphans.Gap);
        }
    }
}
