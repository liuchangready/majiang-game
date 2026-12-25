using System.Threading.Tasks;
using Mahjong.Ai;
using Mahjong.Domain;
using Xunit;

namespace Mahjong.TableRuntime.Tests
{
    public sealed class AiSeatFrameOpeningTests
    {
        [Fact]
        public async Task CaptureUsesSerialObservationAndOpeningEvidence()
        {
            await using ActorHarness harness = P31Fixtures.CreateActor();
            var decision = P31Fixtures.BuildDiscardDecision(harness);
            await harness.OpenDecisionAsync(decision.Pending);
            TableAiSeatFrameResult result = await harness.Actor.CaptureAiSeatFrameAsync(0, TestContext.Current.CancellationToken);
            Assert.True(result.IsCaptured, result.ReasonCode);
            Assert.NotNull(result.Frame);
            Assert.Equal(VisibleEventKind.Start, result.Frame.History.Events[0].Kind);
            Assert.Equal(13, result.Frame.History.Events[0].Tiles.Count);
            Assert.Equal(VisibleEventKind.DoraRevealed, result.Frame.History.Events[1].Kind);
            Assert.Equal(VisibleEventKind.DealerDraw, result.Frame.History.Events[2].Kind);
            Assert.Equal(result.Frame.Observation.MyDrawnTileId, result.Frame.History.Events[2].Tiles[0]);
            Assert.Equal(0, result.Frame.History.StartingRiichiSticks);
        }

        [Fact]
        public async Task MissingDecisionIsRejectedThroughObservationGuard()
        {
            await using ActorHarness harness = P31Fixtures.CreateActor();
            TableAiSeatFrameResult result = await harness.Actor.CaptureAiSeatFrameAsync(0, TestContext.Current.CancellationToken);
            Assert.False(result.IsCaptured);
            Assert.Null(result.Frame);
            Assert.Equal(TableRuntimeReasonCode.StaleDecision, result.ReasonCode);
        }

        [Fact]
        public async Task RestoredMidRoundWithoutPredecessorsRejectsMissingHistory()
        {
            RoundStateMachine initial = P31Fixtures.Dealt("missing-history");
            var transition = initial.Execute(RoundCommand.Discard(initial.RoundId, 0, initial.Tiles.DrawnTile!.Value.Tile));
            Assert.True(transition.IsAccepted);
            RoundStateMachine restored = RoundRecovery.Restore(RoundRecovery.Capture(transition.State!));
            var clock = new ManualTableClock { Now = 1000 };
            var port = new RecordingCommitPort();
            var sink = new RecordingPublicationSink(port);
            var actor = new TableActor(new TableActorOptions {
                RoomId = "missing-history", DecisionClockConfig = new DecisionClockConfig(1000, 0, ReserveScope.Round),
                InitialControllers = P31Fixtures.Controllers(SeatControllerKind.Computer) }, restored, port, clock, sink);
            await using var harness = new ActorHarness(actor, clock, port, sink, restored);
            var decision = P31Fixtures.BuildDiscardDecision(harness);
            Assert.Equal(TableOperationStatus.Configured, (await harness.OpenDecisionAsync(decision.Pending)).Status);
            TableAiSeatFrameResult result = await actor.CaptureAiSeatFrameAsync(1, TestContext.Current.CancellationToken);
            Assert.False(result.IsCaptured);
            Assert.Equal("HISTORY_UNAVAILABLE", result.ReasonCode);
            Assert.Null(result.Frame);
        }
    }
}
