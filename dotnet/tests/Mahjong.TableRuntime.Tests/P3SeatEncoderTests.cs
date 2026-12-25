using System;
using System.Linq;
using System.Threading.Tasks;
using Mahjong.Ai;
using Mahjong.Domain;
using Xunit;

namespace Mahjong.TableRuntime.Tests
{
    public sealed class P3SeatEncoderTests
    {
        [Theory]
        [InlineData(0, 0)]
        [InlineData(1, 3)]
        [InlineData(2, 8)]
        [InlineData(3, 17)]
        public async Task SerialCaptureFeedsDiagnosticsWithoutSideEffects(int dealer, int discards)
        {
            var round = P31Fixtures.Dealt("p3-projection", dealer);
            var openingDraw = round.Tiles.DrawnTile!.Value.Tile;
            for (int i = 0; i < discards; i++)
            {
                var step = round.Execute(RoundCommand.Discard(round.RoundId, round.CurrentSeat, round.Tiles.DrawnTile!.Value.Tile));
                Assert.True(step.IsAccepted);
                round = step.State!;
            }
            var clock = new ManualTableClock { Now = 1000L };
            var port = new RecordingCommitPort();
            var sink = new RecordingPublicationSink(port);
            var actor = new TableActor(new TableActorOptions
            {
                RoomId = "p3",
                DecisionClockConfig = new DecisionClockConfig(1000L, 0L, ReserveScope.Round),
                InitialControllers = P31Fixtures.Controllers(SeatControllerKind.Computer)
            }, round, port, clock, sink);
            await using var harness = new ActorHarness(actor, clock, port, sink, round);
            var pending = P31Fixtures.BuildDiscardDecision(harness);
            Assert.Equal(TableOperationStatus.Configured, (await harness.OpenDecisionAsync(pending.Pending)).Status);
            var captured = await actor.CaptureAiSeatFrameAsync(round.CurrentSeat, TestContext.Current.CancellationToken);
            Assert.NotNull(captured.Frame);
            var frame = captured.Frame;
            var d = Local1300V4Encoder.Diagnose(frame, EncoderStage.Normal, TestContext.Current.CancellationToken);
            Assert.Equal(LayoutStatus.LayoutUnverified, d.Status);
            Assert.Equal((69 - discards) / 69f, d.ReadRow(717)[0]);
            Assert.Equal(15 + discards, d.ReadRow(835).Sum() * 4);
            Assert.Equal(14f, Enumerable.Range(0, 4).Sum(i => d.ReadRow(i).Sum()));
            Assert.Equal(discards, Enumerable.Range(0, 4).Sum(s =>
                Enumerable.Range(0, 4).Sum(layer => d.ReadRow(723 + 7 * s + layer).Sum())));
            Assert.Throws<InvalidOperationException>(() => Local1300V4Encoder.Encode(frame, EncoderStage.Normal));
            if (discards > 0)
            {
                var restored = RoundRecovery.Restore(RoundRecovery.Capture(round));
                var replay = AiVisibleHistoryProjector.Project(restored, frame.Observation, openingDraw);
                Assert.True(replay.IsCaptured, replay.ReasonCode);
                var live = Local1300V4Encoder.DiagnoseWindow(frame, EncoderStage.Normal, TestContext.Current.CancellationToken);
                var recovered = Local1300V4Encoder.DiagnoseWindow(replay.Frame!, EncoderStage.Normal, TestContext.Current.CancellationToken);
                for (int row = 0; row < Local1300V4Encoder.RowCount; row++)
                    Assert.Equal(live.ReadRow(row), recovered.ReadRow(row));
                Assert.Null(AiVisibleHistoryProjector.Project(restored, frame.Observation, round.Tiles.DrawnTile!.Value.Tile).Frame);
            }
            Assert.Empty(port.Requests);
        }
    }
}
