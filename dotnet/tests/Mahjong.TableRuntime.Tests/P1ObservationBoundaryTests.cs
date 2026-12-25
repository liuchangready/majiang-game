using System;
using System.Linq;
using System.Threading.Tasks;
using Mahjong.Ai;
using Mahjong.Domain;
using Xunit;

namespace Mahjong.TableRuntime.Tests
{
    public sealed class P1ObservationBoundaryTests
    {
        private static ActorHarness Create(RoundStateMachine round)
        {
            var clock = new ManualTableClock { Now = 1000L };
            var port = new RecordingCommitPort();
            var sink = new RecordingPublicationSink(port);
            var options = new TableActorOptions
            {
                RoomId = "observation-boundary",
                DecisionClockConfig = new DecisionClockConfig(1000L, 0L, ReserveScope.Round),
                InitialControllers = P31Fixtures.Controllers(SeatControllerKind.Computer)
            };
            var actor = new TableActor(options, round, port, clock, sink);
            return new ActorHarness(actor, clock, port, sink, round);
        }

        private static async Task OpenDiscard(ActorHarness harness)
        {
            var decision = P31Fixtures.BuildDiscardDecision(harness);
            Assert.Equal(TableOperationStatus.Configured,
                (await harness.OpenDecisionAsync(decision.Pending)).Status);
        }

        [Theory]
        [InlineData(0)]
        [InlineData(1)]
        [InlineData(2)]
        [InlineData(3)]
        public async Task ChangingOnlyAnOpponentsHandAndTheNextWallTileLeavesTheDealersFrameUnchanged(int dealer)
        {
            // Same public start and same viewer. Only an opponent and the next live draw differ.
            var original = P31Fixtures.Dealt("privacy", dealer);
            var wall = RecordedRandomDraw.Standard("p31-dealt-privacy").WallOrder.ToArray();
            int other = (dealer + 1) % 4;
            TileId hidden = original.Tiles.TilesInZone(TileZone.Hand, other)[0];
            TileId next = original.Tiles.TileAt(TilePosition.Wall(original.Tiles.WallPointer));
            int a = Array.IndexOf(wall, hidden);
            int b = Array.IndexOf(wall, next);
            (wall[a], wall[b]) = (wall[b], wall[a]);
            var changed = TilePositionMap.CreateDealt(RecordedRandomDraw.Create("hidden-change", wall), dealer);
            Assert.Contains(next, changed.TilesInZone(TileZone.Hand, other));
            Assert.Equal(hidden, changed.TileAt(TilePosition.Wall(changed.WallPointer)));
            Assert.Equal(original.Tiles.TilesInZone(TileZone.Hand, dealer), changed.TilesInZone(TileZone.Hand, dealer));

            await using var first = Create(original);
            await using var second = Create(RoundStateMachine.CreateDealt(original.Spec, changed));
            await OpenDiscard(first);
            await OpenDiscard(second);
            var left = await first.Actor.CaptureAiSeatFrameAsync(dealer, TestContext.Current.CancellationToken);
            var right = await second.Actor.CaptureAiSeatFrameAsync(dealer, TestContext.Current.CancellationToken);
            Assert.NotNull(left.Frame);
            Assert.NotNull(right.Frame);
            Assert.Equivalent(left.Frame, right.Frame, strict: true);
            Assert.Equal(14, left.Frame.Observation.MyHandTileIds.Count);
            Assert.Equal(15, left.Frame.VisibleCounts.Sum());
            Assert.Equal(13, Assert.Single(left.Frame.History.Events, e => e.Kind == VisibleEventKind.Start).Tiles.Count);
            var extra = Assert.Single(left.Frame.History.Events, e => e.Kind == VisibleEventKind.DealerDraw);
            Assert.Equal(original.Tiles.DrawnTile!.Value.Tile, Assert.Single(extra.Tiles));
            Assert.Equal(original.Tiles.DrawnTile!.Value.Tile, left.Frame.Observation.MyDrawnTileId);
            Assert.Empty(first.CommitPort.Requests);
            Assert.Empty(second.CommitPort.Requests);
        }

        [Theory]
        [InlineData(1)]
        [InlineData(2)]
        [InlineData(3)]
        [InlineData(4)]
        [InlineData(17)]
        public async Task CaptureAfterAutomaticDrawsKeepsOnlyViewerDrawsAndPublicDiscards(int count)
        {
            var start = P31Fixtures.Dealt("advance");
            var round = start;
            var expectedDiscards = new System.Collections.Generic.List<TileId>();
            for (int i = 0; i < count; ++i)
            {
                TileId draw = round.Tiles.DrawnTile!.Value.Tile;
                TileId discard = i % 2 == 0 ? draw :
                    round.Tiles.TilesInZone(TileZone.Hand, round.CurrentSeat).First(t => t != draw);
                expectedDiscards.Add(discard);
                RoundTransition step = round.Execute(RoundCommand.Discard(round.RoundId, round.CurrentSeat, discard));
                Assert.True(step.IsAccepted);
                round = step.State!;
            }

            await using var harness = Create(round);
            await OpenDiscard(harness);
            var captured = await harness.Actor.CaptureAiSeatFrameAsync(round.CurrentSeat,
                TestContext.Current.CancellationToken);
            Assert.NotNull(captured.Frame);
            var frame = captured.Frame;
            var history = frame.History.Events;
            var opening = Assert.Single(history, e => e.Kind == VisibleEventKind.Start);
            Assert.Equal(13, opening.Tiles.Count);
            Assert.Equal(round.CurrentSeat, opening.Seat);
            var draws = history.Where(e => e.Kind is VisibleEventKind.Draw or VisibleEventKind.DealerDraw).ToArray();
            Assert.Equal(VisibleEventKind.DealerDraw, draws[0].Kind);
            Assert.Equal(count + 1, draws.Length);
            for (int i = 0; i < draws.Length; ++i)
            {
                Assert.Equal(i % 4, draws[i].Seat);
                if (draws[i].Seat == round.CurrentSeat) Assert.Single(draws[i].Tiles);
                else Assert.Empty(draws[i].Tiles);
            }
            Assert.Equal(round.Tiles.DrawnTile!.Value.Tile, Assert.Single(draws[^1].Tiles));
            var discards = history.Where(e => e.Kind == VisibleEventKind.Discard).ToArray();
            Assert.Equal(expectedDiscards, discards.Select(e => Assert.Single(e.Tiles)));
            for (int i = 0; i < discards.Length; ++i)
                Assert.Equal(i % 2 == 0, discards[i].Tsumogiri);
            Assert.Empty(harness.CommitPort.Requests);
        }

        private static RoundStateMachine Opening(RoundSpec spec, int[] dealerTiles, params int[] secondSeatTiles)
        {
            // With an ordered wall each entity value is its original wall index.
            var ordered = RecordedRandomDraw.Standard("seat-layout");
            var layout = TilePositionMap.CreateDealt(ordered, 0);
            var wall = ordered.WallOrder.ToArray();
            void Place(int seat, int[] desired)
            {
                for (int i = 0; i < desired.Length; i++)
                {
                    int index = layout.TileAt(TilePosition.Hand(seat, i)).Value;
                    int from = Array.IndexOf(wall, new TileId(desired[i]));
                    (wall[index], wall[from]) = (wall[from], wall[index]);
                }
            }

            Place(0, dealerTiles);
            Place(1, secondSeatTiles);
            var tiles = TilePositionMap.CreateDealt(RecordedRandomDraw.Create("p1-opening", wall), 0);
            return RoundStateMachine.CreateDealt(spec, tiles);
        }

        private static RoundStateMachine Step(RoundStateMachine from, RoundCommand command)
        {
            RoundTransition step = from.Execute(command);
            Assert.True(step.IsAccepted, step.Error?.Message);
            return step.State!;
        }

        private static async Task<SeatFrame> CaptureDiscard(RoundStateMachine round)
        {
            await using var harness = Create(round);
            await OpenDiscard(harness);
            var captured = await harness.Actor.CaptureAiSeatFrameAsync(round.CurrentSeat,
                TestContext.Current.CancellationToken);
            Assert.True(captured.IsCaptured, captured.ReasonCode);
            return captured.Frame!;
        }

        private static async Task<SeatFrame> CaptureResponse(RoundStateMachine round, int seat)
        {
            await using var harness = Create(round);
            var pass = new LegalActionOption(LegalActionKind.Pass, seat, null, "pass");
            var pending = new PendingDecision(new DecisionKey(round.RoundId, seat, "response"), 0L,
                new[] { pass }, null);
            Assert.Equal(TableOperationStatus.Configured, (await harness.OpenDecisionAsync(pending)).Status);
            var response = await harness.Actor.CaptureAiSeatFrameAsync(seat, TestContext.Current.CancellationToken);
            Assert.True(response.IsCaptured, response.ReasonCode);
            return response.Frame!;
        }

        private static void CheckRestoredHistory(RoundStateMachine state, SeatFrame live, TileId openingDraw)
        {
            var restored = RoundRecovery.Restore(RoundRecovery.Capture(state));
            var projected = AiVisibleHistoryProjector.Project(restored, live.Observation, openingDraw);
            Assert.True(projected.IsCaptured, projected.ReasonCode);
            Assert.Equal(live.VisibleCounts, projected.Frame!.VisibleCounts);
            Assert.Equal(live.History.Events[0].Tiles.OrderBy(t => t.Value),
                projected.Frame.History.Events[0].Tiles.OrderBy(t => t.Value));
            Assert.Equivalent(live.History.Events.Skip(1).ToArray(),
                projected.Frame.History.Events.Skip(1).ToArray(), strict: true);
        }

        private static RoundStateMachine Called(VisibleEventKind kind, out TileId openingDraw)
        {
            var spec = P31Fixtures.Dealt("call").Spec;
            bool chi = kind == VisibleEventKind.Chi;
            var start = Opening(spec, new[] { 8 }, chi ? 0 : 9, chi ? 4 : 10, 11);
            openingDraw = start.Tiles.DrawnTile!.Value.Tile;
            var window = Step(start, RoundCommand.Discard(spec.RoundId, 0, new TileId(8), new[] { 1 }));
            return Step(window, kind switch
            {
                VisibleEventKind.Chi => RoundCommand.Chi(spec.RoundId, 1, new TileId(8), new TileId(0), new TileId(4)),
                VisibleEventKind.Pon => RoundCommand.Pon(spec.RoundId, 1, new TileId(8), new TileId(9), new TileId(10)),
                VisibleEventKind.OpenKan => RoundCommand.OpenKan(spec.RoundId, 1, new TileId(8),
                    new TileId(9), new TileId(10), new TileId(11)),
                _ => throw new ArgumentOutOfRangeException(nameof(kind))
            });
        }

        [Theory]
        [InlineData(VisibleEventKind.Chi)]
        [InlineData(VisibleEventKind.Pon)]
        [InlineData(VisibleEventKind.OpenKan)]
        public async Task CallerSeesClaimedTileOnceAndLaterViewerNeverReceivesPrivateDraws(VisibleEventKind kind)
        {
            var round = Called(kind, out var initialDraw);
            SeatFrame caller = await CaptureDiscard(round);
            CheckRestoredHistory(round, caller, initialDraw);
            var meld = Assert.Single(caller.History.Events, e => e.Kind == kind);
            Assert.Equal(0, meld.SourceSeat);
            Assert.Equal(1, meld.Seat);
            Assert.Equal(new TileId(8), meld.Tiles[0]);
            bool kan = kind == VisibleEventKind.OpenKan;
            Assert.Equal(kan ? 4 : 3, meld.Tiles.Count);
            Assert.Equal(kan ? 16 : 15, caller.VisibleCounts.Sum());
            Assert.Single(caller.History.Events, e => e.Kind == VisibleEventKind.DoraRevealed);
            var next = Step(round, P31Fixtures.DiscardCurrent(round));
            SeatFrame observer = await CaptureDiscard(next);
            CheckRestoredHistory(next, observer, initialDraw);
            var exposed = Assert.Single(observer.History.Events, e => e.Kind == kind);
            Assert.Equal(meld.Tiles, exposed.Tiles);
            Assert.Equal(kan ? 2 : 1, observer.History.Events.Count(e => e.Kind == VisibleEventKind.DoraRevealed));
            if (kan)
            {
                Assert.Single(Assert.Single(caller.History.Events, e => e.Kind == VisibleEventKind.RinshanDraw).Tiles);
                Assert.Empty(Assert.Single(observer.History.Events, e => e.Kind == VisibleEventKind.RinshanDraw).Tiles);
            }
        }

        [Fact]
        public async Task DealingFromTheWallMatchesACreatedOpening()
        {
            var direct = P31Fixtures.Dealt("stacking", dealer: 3);
            var wall = TilePositionMap.CreateWall(RecordedRandomDraw.Standard("p31-dealt-stacking"));
            var unstarted = RoundStateMachine.CreateUnstarted(direct.Spec, wall);
            var dealt = Step(unstarted, RoundCommand.StartStacking(direct.RoundId));
            var first = await CaptureDiscard(direct);
            var second = await CaptureDiscard(dealt);
            Assert.Equivalent(first.History.Events, second.History.Events, strict: true);
            Assert.Equal(first.VisibleCounts, second.VisibleCounts);
        }

        [Fact]
        public async Task ClosedAndCancelledRequestsReturnNoFrame()
        {
            await using var harness = Create(P31Fixtures.Dealt("closed-actor"));
            await OpenDiscard(harness);
            var cancelled = new System.Threading.CancellationToken(canceled: true);
            await Assert.ThrowsAnyAsync<OperationCanceledException>(async () =>
            {
                await harness.Actor.CaptureAiSeatFrameAsync(0, cancelled);
            });
            await harness.CloseAsync();
            var closed = await harness.Actor.CaptureAiSeatFrameAsync(0, TestContext.Current.CancellationToken);
            Assert.Equal(TableAiObservationStatus.Closed, closed.Status);
            Assert.Equal(TableRuntimeReasonCode.ActorClosed, closed.ReasonCode);
            Assert.Null(closed.Frame);
        }

        [Fact]
        public async Task IdenticalRecoveredWindowAcceptsOnlyTheFreshCapture()
        {
            await using var harness = Create(P31Fixtures.Dealt("frame-recovery"));
            var decision = P31Fixtures.BuildDiscardDecision(harness);
            Assert.Equal(TableOperationStatus.Configured, (await harness.OpenDecisionAsync(decision.Pending)).Status);
            var ct = TestContext.Current.CancellationToken;
            var old = await harness.Actor.CaptureAiSeatFrameAsync(0, ct);
            Assert.True(old.IsCaptured, old.ReasonCode);
            var snapshot = await harness.GetSnapshotAsync();
            var control = P31Fixtures.ControlSnapshot(Enumerable.Range(0, 4)
                .Select(seat => P31Fixtures.Connected(SeatControllerKind.Computer, 0L, seat)).ToArray());
            Assert.Equal(TableOperationStatus.Configured, (await harness.BeginRecoveryAsync("frame fence")).Status);
            var pending = decision.Pending;
            var recovered = new TableRecoveredDecision(pending.Key, 0L, pending.Candidates,
                pending.DrawnTile, 1000L, 0L, 0L);
            var baseline = new TableRecoveryBaseline(harness.InitialRound, snapshot.StateVersion,
                snapshot.LastEventSeq, snapshot.OwnerEpoch, new TableControlRecoveryBaseline(control, 0L),
                new TableRecoveryTiming(new[] { recovered }));
            Assert.Equal(TableOperationStatus.Configured, (await harness.CompleteRecoveryAsync(baseline)).Status);

            var fresh = await harness.Actor.CaptureAiSeatFrameAsync(0, ct);
            Assert.True(fresh.IsCaptured, fresh.ReasonCode);
            Assert.Equivalent(old.Frame!.History.Events, fresh.Frame!.History.Events, strict: true);
            AiDecision Choose(SeatFrame frame) => new AiDecision(frame.Observation,
                new CommandIntent(frame.Observation, decision.Chosen, "frame-test", 1), 0d);
            var stale = await harness.CompleteAiAsync(Choose(old.Frame));
            Assert.Equal(TableOperationStatus.Rejected, stale.Status);
            Assert.Equal(TableRuntimeReasonCode.StaleRecoveryGeneration, stale.ReasonCode);
            Assert.Empty(stale.Entries);
            Assert.Empty(harness.CommitPort.Requests);
            var result = await harness.CompleteAiAsync(Choose(fresh.Frame));
            Assert.Contains(result.Entries, e => e.Kind == TickEntryKind.AiAccepted &&
                e.Transition?.Status == TableOperationStatus.Accepted);
            Assert.Single(harness.CommitPort.Requests);
        }

        [Fact]
        public async Task ClosedKanRevealsSecondDoraAndRetainsRinshanIdentity()
        {
            var start = Opening(P31Fixtures.Dealt("closed").Spec, new[] { 0, 1, 2, 3 });
            var kan = Step(start, RoundCommand.ClosedKan(start.RoundId, 0,
                new TileId(0), new TileId(1), new TileId(2), new TileId(3)));
            var frame = await CaptureDiscard(kan);
            CheckRestoredHistory(kan, frame, start.Tiles.DrawnTile!.Value.Tile);
            Assert.Equal(4, Assert.Single(frame.History.Events, e => e.Kind == VisibleEventKind.ClosedKan).Tiles.Count);
            Assert.Equal(2, frame.History.Events.Count(e => e.Kind == VisibleEventKind.DoraRevealed));
            var draw = Assert.Single(frame.History.Events, e => e.Kind == VisibleEventKind.RinshanDraw);
            Assert.Equal(kan.Tiles.DrawnTile!.Value.Tile, Assert.Single(draw.Tiles));
            Assert.Equal(17, frame.VisibleCounts.Sum());
        }

        [Fact]
        public async Task FourthPublicTileIsKnownDuringChankanAndNotCountedAgainAfterPass()
        {
            var round = Called(VisibleEventKind.Pon, out var initialDraw);
            // Discard after pon, then play back to the caller without consuming the fourth 3m.
            var other = round.Tiles.TilesInZone(TileZone.Hand, 1).First(t => t.TypeIndex != 2);
            round = Step(round, RoundCommand.Discard(round.RoundId, 1, other));
            for (int i = 0; i < 3; i++)
                round = Step(round, P31Fixtures.DiscardCurrent(round));

            var pending = Step(round, RoundCommand.AddedKan(round.RoundId, 1, new TileId(11), new[] { 2 }));
            var response = await CaptureResponse(pending, 2);
            Assert.Single(response.History.Events, e => e.Kind == VisibleEventKind.ChankanWindow);
            Assert.DoesNotContain(response.History.Events, e => e.Kind == VisibleEventKind.AddedKan);
            Assert.Equal(4, response.VisibleCounts[2]);
            var confirmed = Step(pending, RoundCommand.Pass(round.RoundId, 2));
            var own = await CaptureDiscard(confirmed);
            CheckRestoredHistory(confirmed, own, initialDraw);
            Assert.Single(own.History.Events, e => e.Kind == VisibleEventKind.AddedKan);
            Assert.Equal(4, own.VisibleCounts[2]);
            Assert.Single(own.History.Events, e => e.Kind == VisibleEventKind.RinshanDraw);
        }

        [Fact]
        public async Task RiichiIsDeclaredBeforeResponsesButAcceptedOnlyAfterTheWindowCloses()
        {
            var spec = new RoundSpec("riichi-timing", 0, 1, 0, 1,
                new long[] { 26000, 23000, 23000, 26000 }, 2);
            // Dealer starts with 123m 123s 123p EEE 5m. Discard the extra 9p to declare.
            int[] targets = { 0, 4, 8, 36, 40, 44, 72, 76, 80, 108, 109, 110, 16, 104 };
            var initial = Opening(spec, targets);
            var declaration = initial.Execute(RoundCommand.Riichi(spec.RoundId, 0, new TileId(104), new[] { 1 }));
            Assert.True(declaration.IsAccepted);
            var pending = declaration.State!;
            var history = (await CaptureResponse(pending, 1)).History;
            Assert.Equal(26000, history.StartingScores[0]);
            Assert.Equal(2, history.StartingRiichiSticks);
            Assert.Single(history.Events, e => e.Kind == VisibleEventKind.RiichiDeclared && e.Seat == 0);
            Assert.DoesNotContain(history.Events, e => e.Kind == VisibleEventKind.RiichiAccepted);

            var passed = pending.Execute(RoundCommand.Pass(spec.RoundId, 1));
            Assert.True(passed.IsAccepted);
            var frame = await CaptureDiscard(passed.State!);
            CheckRestoredHistory(passed.State!, frame, initial.Tiles.DrawnTile!.Value.Tile);
            Assert.Equal(26000, frame.History.StartingScores[0]);
            Assert.Equal(25000, frame.Observation.Scores[0]);
            Assert.Equal(2, frame.History.StartingRiichiSticks);
            Assert.Equal(3, frame.Observation.RiichiSticks);
            Assert.Equal(new[] { VisibleEventKind.RiichiDeclared, VisibleEventKind.Discard,
                VisibleEventKind.RiichiAccepted, VisibleEventKind.Draw },
                frame.History.Events.SkipWhile(e => e.Kind != VisibleEventKind.RiichiDeclared).Select(e => e.Kind));
        }

        [Fact]
        public async Task NoPendingWindowOrExpiredWindowCannotReturnPrivateFrames()
        {
            await using var harness = Create(P31Fixtures.Dealt("admission"));
            var ct = TestContext.Current.CancellationToken;
            Assert.Null((await harness.Actor.CaptureAiSeatFrameAsync(0, ct)).Frame);
            await OpenDiscard(harness);
            Assert.Null((await harness.Actor.CaptureAiSeatFrameAsync(1, ct)).Frame);
            var live = await harness.Actor.CaptureAiSeatFrameAsync(0, ct);
            Assert.NotNull(live.Frame);
            harness.Clock.Now = live.Frame.Observation.DecisionDeadlineMillis;
            Assert.Null((await harness.Actor.CaptureAiSeatFrameAsync(0, ct)).Frame);
            Assert.Empty(harness.CommitPort.Requests);
        }
    }
}
