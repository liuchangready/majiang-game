using System;
using System.Linq;
using Mahjong.Domain;
using Xunit;

namespace Mahjong.Ai.Tests
{
    public sealed class P51ResponseTests
    {
        private static SeatFrame AddIndicator(SeatFrame f, bool mismatch)
        {
            var o = f.Observation;
            var h = f.History;
            var marker = ModelTileMapping.ToTile(30, 0);
            var events = h.Events.Append(new VisibleEvent(VisibleEventKind.DoraRevealed, -1,
                new[] { mismatch ? ModelTileMapping.ToTile(29, 0) : marker })).ToArray();
            var observation = new AiObservation(o.SessionId, o.DecisionKey, o.ControlEpoch, o.StateVersion,
                o.DecisionDeadlineMillis, o.Phase, o.DealerSeat, o.RoundWind, o.RoundNumber, o.HonbaSticks,
                o.RiichiSticks, o.RemainingWallCount, o.MyHandTileIds, o.MyDrawnTileId, o.MyMelds,
                o.VisibleMelds, o.VisibleDiscards, o.VisibleDoraIndicators.Append(marker).ToArray(), o.Scores,
                o.LegalActions, o.BasicContext);
            return new SeatFrame(observation, new VisibleHistory(h.SessionId, h.DecisionKey, h.ControlEpoch,
                h.StateVersion, h.DeadlineMillis, h.Phase, h.StartingScores, h.StartingRiichiSticks, events));
        }

        [Fact]
        public void ResponseKeepsTheDiscardAsModelBoundaryWithoutEditingTheHost()
        {
            var token = TestContext.Current.CancellationToken;
            var original = P5GoalCases.Response(true);
            var pending = AddIndicator(original, false);
            var expected = Local1300V4Encoder.DiagnoseWindow(original, EncoderStage.Normal, token);
            var actual = Local1300V4Encoder.DiagnoseWindow(pending, EncoderStage.Normal, token);
            Assert.Equal(expected.NativeMask, actual.NativeMask);
            for (int i = 0; i < Local1300V4Encoder.RowCount; i++)
                Assert.Equal(expected.ReadRow(i), actual.ReadRow(i));
            Assert.Equal(2, pending.Observation.VisibleDoraIndicators.Count);
            Assert.Equal(VisibleEventKind.DoraRevealed, pending.History.Events.Last().Kind);
            Assert.Equal(1, pending.VisibleCounts[30]);
            Assert.Throws<InvalidOperationException>(() => Local1300V4Encoder.DiagnoseNativeMask(
                AddIndicator(original, true), EncoderStage.Normal, token));
        }

        [Fact]
        public void PostCallProjectionPreservesPhysicalAndSequenceRestrictions()
        {
            var o = P5GoalCases.Response(false).Observation;
            var call = o.LegalActions[0].Tiles;
            bool Allowed(TileId tile) => Local1300V4Encoder.MayDiscardAfterCall(true, call, tile);
            Assert.False(Allowed(call[1]));
            Assert.False(Allowed(ModelTileMapping.ToTile(4, 0)));
            Assert.False(Allowed(ModelTileMapping.ToTile(7, 0)));
            Assert.True(Allowed(ModelTileMapping.ToTile(5, 1)));
            Assert.True(Allowed(ModelTileMapping.ToTile(8, 0)));
        }
    }
}
